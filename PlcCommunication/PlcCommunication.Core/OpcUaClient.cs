using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Configuration;
using System.Collections.Concurrent;

namespace PlcCommunication.Core
{
    /// <summary>
    /// OPC UA 数据变化事件参数
    /// </summary>
    public class OpcUaDataChangedEventArgs : EventArgs
    {
        /// <summary>
        /// 变化的节点地址
        /// </summary>
        public string NodeId { get; set; } = string.Empty;

        /// <summary>
        /// 新值
        /// </summary>
        public object? Value { get; set; }

        /// <summary>
        /// 服务器时间戳
        /// </summary>
        public DateTime ServerTimestamp { get; set; }

        /// <summary>
        /// 源时间戳（设备时间）
        /// </summary>
        public DateTime SourceTimestamp { get; set; }

        /// <summary>
        /// 状态码
        /// </summary>
        public uint StatusCode { get; set; }

        /// <summary>
        /// 是否状态正常
        /// </summary>
        public bool IsGood => Opc.Ua.StatusCode.IsGood(new Opc.Ua.StatusCode(StatusCode));
    }

    /// <summary>
    /// OPC UA 批量数据变化事件参数
    /// </summary>
    public class OpcUaBatchDataChangedEventArgs : EventArgs
    {
        /// <summary>
        /// 所有变化的数据项
        /// </summary>
        public List<OpcUaDataChangedEventArgs> Changes { get; set; } = new();

        /// <summary>
        /// 时间戳
        /// </summary>
        public DateTime Timestamp { get; set; } = DateTime.Now;
    }

    /// <summary>
    /// OPC UA 客户端实现
    /// </summary>
    public class OpcUaClient : IPlcClient
    {
        private readonly OpcUaConnectionConfig _config;
        private ApplicationConfiguration? _appConfig;
        private Session? _session;
        private readonly object _lock = new();
        private bool _disposed;
        private CancellationTokenSource? _reconnectCts;

        // 订阅相关字段
        private Subscription? _subscription;
        private readonly Dictionary<string, MonitoredItem> _monitoredItems = new();
        private readonly object _subscriptionLock = new();
        private bool _isSubscriptionActive;
        private List<string>? _pendingResubscribeNodes;

        // 数据变化缓冲（用于批量推送）
        private readonly ConcurrentQueue<OpcUaDataChangedEventArgs> _dataChangeBuffer = new();
        private CancellationTokenSource? _bufferFlushCts;
        private Task? _bufferFlushTask;
        private const int BufferFlushIntervalMs = 100;

        /// <summary>
        /// 连接状态变化事件
        /// </summary>
        public event EventHandler<bool>? ConnectionStateChanged;

        /// <summary>
        /// 单个数据变化事件
        /// </summary>
        public event EventHandler<OpcUaDataChangedEventArgs>? DataChanged;

        /// <summary>
        /// 批量数据变化事件（推荐使用，减少事件触发次数）
        /// </summary>
        public event EventHandler<OpcUaBatchDataChangedEventArgs>? BatchDataChanged;

        /// <summary>
        /// 订阅状态变化事件
        /// </summary>
        public event EventHandler<bool>? SubscriptionStateChanged;

        /// <summary>
        /// 是否已连接
        /// </summary>
        public bool IsConnected => _session?.Connected ?? false;

        /// <summary>
        /// 协议类型
        /// </summary>
        public ProtocolType Protocol => ProtocolType.OpcUa;

        /// <summary>
        /// 连接配置
        /// </summary>
        public OpcUaConnectionConfig Config => _config;

        /// <summary>
        /// 订阅是否活动
        /// </summary>
        public bool IsSubscriptionActive => _isSubscriptionActive;

        /// <summary>
        /// 监控项数量
        /// </summary>
        public int MonitoredItemCount
        {
            get
            {
                lock (_subscriptionLock)
                {
                    return _monitoredItems.Count;
                }
            }
        }

        /// <summary>
        /// 构造函数
        /// </summary>
        /// <param name="config">OPC UA 连接配置</param>
        public OpcUaClient(OpcUaConnectionConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
        }

        /// <summary>
        /// 构造函数（使用端点URL）
        /// </summary>
        /// <param name="endpointUrl">OPC UA 服务器端点 URL</param>
        public OpcUaClient(string endpointUrl)
        {
            _config = new OpcUaConnectionConfig { EndpointUrl = endpointUrl };
        }

        /// <summary>
        /// 连接到 OPC UA 服务器
        /// </summary>
        public async Task<bool> ConnectAsync()
        {
            try
            {
                lock (_lock)
                {
                    if (IsConnected) return true;
                }

                System.Diagnostics.Debug.WriteLine($"开始连接 OPC UA 服务器: {_config.EndpointUrl}");
                System.Diagnostics.Debug.WriteLine($"  安全策略: {_config.SecurityPolicy}");
                System.Diagnostics.Debug.WriteLine($"  安全模式: {_config.SecurityMode}");
                System.Diagnostics.Debug.WriteLine($"  认证方式: {_config.AuthType}");

                // 创建应用程序配置
                _appConfig = await CreateApplicationConfigurationAsync();

                // 获取端点
                var selectedEndpoint = await SelectEndpointAsync();
                if (selectedEndpoint == null)
                {
                    throw new Exception($"无法找到合适的端点: {_config.EndpointUrl}");
                }

                // 创建端点配置
                var endpointConfig = EndpointConfiguration.Create(_appConfig);
                var endpoint = new ConfiguredEndpoint(null, selectedEndpoint, endpointConfig);

                // 创建用户身份
                var userIdentity = CreateUserIdentity(selectedEndpoint);

                System.Diagnostics.Debug.WriteLine($"创建用户身份: 类型={_config.AuthType}, 用户名={_config.UserName ?? "(空)"}");

                // 创建会话
                _session = await Session.Create(
                    _appConfig,
                    endpoint,
                    false,
                    false,
                    _config.ApplicationName,
                    _config.SessionTimeout,
                    userIdentity,
                    null
                );

                // 订阅保活事件
                _session.KeepAlive += Session_KeepAlive;

                System.Diagnostics.Debug.WriteLine("OPC UA 连接成功！");
                ConnectionStateChanged?.Invoke(this, true);
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"OPC UA 连接失败: {ex.Message}");
                System.Diagnostics.Debug.WriteLine($"  异常类型: {ex.GetType().Name}");
                if (ex.InnerException != null)
                {
                    System.Diagnostics.Debug.WriteLine($"  内部异常: {ex.InnerException.Message}");
                }
                return false;
            }
        }

        /// <summary>
        /// 断开连接
        /// </summary>
        public async Task DisconnectAsync()
        {
            try
            {
                _reconnectCts?.Cancel();

                // 先删除订阅
                await DeleteSubscriptionAsync();

                // 使用局部变量避免异步操作中的空引用
                var session = _session;
                _session = null;  // 先置空防止重复断开

                if (session != null)
                {
                    try
                    {
                        session.KeepAlive -= Session_KeepAlive;
                    }
                    catch { }

                    try
                    {
                        if (session.Connected)
                        {
                            await session.CloseAsync();
                        }
                    }
                    catch { }

                    try
                    {
                        session.Dispose();
                    }
                    catch { }
                }

                ConnectionStateChanged?.Invoke(this, false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"OPC UA 断开连接失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 检测连接是否可用
        /// </summary>
        public async Task<bool> CheckConnectionAsync()
        {
            try
            {
                if (_session == null || !_session.Connected)
                    return false;

                // 读取服务器状态节点来验证连接
                var serverStateNode = new NodeId(Variables.Server_ServerStatus_State);
                var value = await ReadNodeValueAsync(serverStateNode);
                return value != null;
            }
            catch
            {
                return false;
            }
        }

        #region 数据读取方法

        /// <summary>
        /// 读取布尔值
        /// </summary>
        /// <param name="address">NodeId 字符串，如 "ns=2;s=Channel1.Device1.Tag1"</param>
        public async Task<bool> ReadBoolAsync(string address)
        {
            var value = await ReadNodeValueAsync(address);
            return Convert.ToBoolean(value);
        }

        /// <summary>
        /// 读取字节
        /// </summary>
        public async Task<byte> ReadByteAsync(string address)
        {
            var value = await ReadNodeValueAsync(address);
            return Convert.ToByte(value);
        }

        /// <summary>
        /// 读取字（UInt16）
        /// </summary>
        public async Task<ushort> ReadWordAsync(string address)
        {
            var value = await ReadNodeValueAsync(address);
            return Convert.ToUInt16(value);
        }

        /// <summary>
        /// 读取双字（UInt32）
        /// </summary>
        public async Task<uint> ReadDWordAsync(string address)
        {
            var value = await ReadNodeValueAsync(address);
            return Convert.ToUInt32(value);
        }

        /// <summary>
        /// 读取整数（Int16）
        /// </summary>
        public async Task<short> ReadIntAsync(string address)
        {
            var value = await ReadNodeValueAsync(address);
            return Convert.ToInt16(value);
        }

        /// <summary>
        /// 读取双整数（Int32）
        /// </summary>
        public async Task<int> ReadDIntAsync(string address)
        {
            var value = await ReadNodeValueAsync(address);
            return Convert.ToInt32(value);
        }

        /// <summary>
        /// 读取实数（Float）
        /// </summary>
        public async Task<float> ReadRealAsync(string address)
        {
            var value = await ReadNodeValueAsync(address);
            return Convert.ToSingle(value);
        }

        /// <summary>
        /// 读取双精度浮点数
        /// </summary>
        public async Task<double> ReadDoubleAsync(string address)
        {
            var value = await ReadNodeValueAsync(address);
            return Convert.ToDouble(value);
        }

        /// <summary>
        /// 读取字符串
        /// </summary>
        public async Task<string> ReadStringAsync(string address)
        {
            var value = await ReadNodeValueAsync(address);
            return value?.ToString() ?? string.Empty;
        }

        /// <summary>
        /// 读取节点值（通用方法）
        /// </summary>
        /// <param name="address">NodeId 字符串</param>
        /// <returns>节点值</returns>
        public async Task<object?> ReadNodeValueAsync(string address)
        {
            var nodeId = ParseNodeId(address);
            return await ReadNodeValueAsync(nodeId);
        }

        /// <summary>
        /// 读取节点值
        /// </summary>
        private async Task<object?> ReadNodeValueAsync(NodeId nodeId)
        {
            EnsureConnected();

            var readValue = new ReadValueId
            {
                NodeId = nodeId,
                AttributeId = Attributes.Value
            };

            var requestHeader = new RequestHeader();
            var readValueCollection = new ReadValueIdCollection { readValue };

            var response = await _session!.ReadAsync(
                requestHeader,
                0,
                TimestampsToReturn.Neither,
                readValueCollection,
                CancellationToken.None
            );

            var results = response.Results;
            var diagnosticInfos = response.DiagnosticInfos;

            ClientBase.ValidateResponse(results, readValueCollection);
            ClientBase.ValidateDiagnosticInfos(diagnosticInfos, readValueCollection);

            if (StatusCode.IsBad(results[0].StatusCode))
            {
                throw new Exception($"读取节点失败: {results[0].StatusCode}");
            }

            return results[0].Value;
        }

        /// <summary>
        /// 批量读取多个变量（高性能）- 实现 IPlcClient 接口
        /// </summary>
        /// <param name="requests">变量读取请求列表</param>
        /// <returns>地址与值的字典</returns>
        public async Task<Dictionary<string, object?>> ReadBatchAsync(IEnumerable<VariableReadRequest> requests)
        {
            var requestList = requests.ToList();
            if (requestList.Count == 0)
                return new Dictionary<string, object?>();

            var addresses = requestList.Select(r => r.Address).ToArray();
            return await ReadNodesAsync(addresses);
        }

        /// <summary>
        /// 批量读取节点值
        /// </summary>
        /// <param name="addresses">NodeId 字符串数组</param>
        /// <returns>节点值字典</returns>
        public async Task<Dictionary<string, object?>> ReadNodesAsync(string[] addresses)
        {
            EnsureConnected();

            var readValueCollection = new ReadValueIdCollection();
            foreach (var address in addresses)
            {
                readValueCollection.Add(new ReadValueId
                {
                    NodeId = ParseNodeId(address),
                    AttributeId = Attributes.Value
                });
            }

            var response = await _session!.ReadAsync(
                new RequestHeader(),
                0,
                TimestampsToReturn.Neither,
                readValueCollection,
                CancellationToken.None
            );

            var results = response.Results;
            var result = new Dictionary<string, object?>();

            for (int i = 0; i < addresses.Length; i++)
            {
                result[addresses[i]] = StatusCode.IsGood(results[i].StatusCode)
                    ? results[i].Value
                    : null;
            }

            return result;
        }

        #endregion

        #region 数据写入方法

        /// <summary>
        /// 写入布尔值
        /// </summary>
        public async Task WriteBoolAsync(string address, bool value)
        {
            await WriteNodeValueAsync(address, value);
        }

        /// <summary>
        /// 写入字节
        /// </summary>
        public async Task WriteByteAsync(string address, byte value)
        {
            await WriteNodeValueAsync(address, value);
        }

        /// <summary>
        /// 写入字（UInt16）
        /// </summary>
        public async Task WriteWordAsync(string address, ushort value)
        {
            await WriteNodeValueAsync(address, value);
        }

        /// <summary>
        /// 写入双字（UInt32）
        /// </summary>
        public async Task WriteDWordAsync(string address, uint value)
        {
            await WriteNodeValueAsync(address, value);
        }

        /// <summary>
        /// 写入整数（Int16）
        /// </summary>
        public async Task WriteIntAsync(string address, short value)
        {
            await WriteNodeValueAsync(address, value);
        }

        /// <summary>
        /// 写入双整数（Int32）
        /// </summary>
        public async Task WriteDIntAsync(string address, int value)
        {
            await WriteNodeValueAsync(address, value);
        }

        /// <summary>
        /// 写入实数（Float）
        /// </summary>
        public async Task WriteRealAsync(string address, float value)
        {
            await WriteNodeValueAsync(address, value);
        }

        /// <summary>
        /// 写入双精度浮点数
        /// </summary>
        public async Task WriteDoubleAsync(string address, double value)
        {
            await WriteNodeValueAsync(address, value);
        }

        /// <summary>
        /// 写入字符串
        /// </summary>
        public async Task WriteStringAsync(string address, string value)
        {
            await WriteNodeValueAsync(address, value);
        }

        /// <summary>
        /// 写入节点值（通用方法）
        /// </summary>
        public async Task WriteNodeValueAsync(string address, object value)
        {
            EnsureConnected();

            var nodeId = ParseNodeId(address);
            var writeValue = new WriteValue
            {
                NodeId = nodeId,
                AttributeId = Attributes.Value,
                Value = new DataValue(new Variant(value))
            };

            var writeValueCollection = new WriteValueCollection { writeValue };

            var response = await _session!.WriteAsync(
                new RequestHeader(),
                writeValueCollection,
                CancellationToken.None
            );

            var results = response.Results;
            var diagnosticInfos = response.DiagnosticInfos;

            ClientBase.ValidateResponse(results, writeValueCollection);
            ClientBase.ValidateDiagnosticInfos(diagnosticInfos, writeValueCollection);

            if (StatusCode.IsBad(results[0]))
            {
                throw new Exception($"写入节点失败: {results[0]}");
            }
        }

        /// <summary>
        /// 批量写入节点值
        /// </summary>
        public async Task WriteNodesAsync(Dictionary<string, object> values)
        {
            EnsureConnected();

            var writeValueCollection = new WriteValueCollection();
            foreach (var kvp in values)
            {
                writeValueCollection.Add(new WriteValue
                {
                    NodeId = ParseNodeId(kvp.Key),
                    AttributeId = Attributes.Value,
                    Value = new DataValue(new Variant(kvp.Value))
                });
            }

            var response = await _session!.WriteAsync(
                new RequestHeader(),
                writeValueCollection,
                CancellationToken.None
            );

            var results = response.Results;
            for (int i = 0; i < results.Count; i++)
            {
                if (StatusCode.IsBad(results[i]))
                {
                    throw new Exception($"写入节点失败: {values.Keys.ElementAt(i)} - {results[i]}");
                }
            }
        }

        #endregion

        #region 节点浏览方法

        /// <summary>
        /// 浏览节点
        /// </summary>
        /// <param name="nodeId">父节点 ID，为空则浏览根节点</param>
        /// <returns>子节点列表</returns>
        public async Task<List<ReferenceDescription>> BrowseNodesAsync(string? nodeId = null)
        {
            EnsureConnected();

            var startNodeId = string.IsNullOrEmpty(nodeId)
                ? ObjectIds.ObjectsFolder
                : ParseNodeId(nodeId);

            var browseDescription = new BrowseDescription
            {
                NodeId = startNodeId,
                BrowseDirection = BrowseDirection.Forward,
                ReferenceTypeId = ReferenceTypeIds.HierarchicalReferences,
                IncludeSubtypes = true,
                // 不限制节点类型，显示所有类型的节点（包括数据块等）
                NodeClassMask = 0,
                ResultMask = (uint)BrowseResultMask.All
            };

            var browseDescriptionCollection = new BrowseDescriptionCollection { browseDescription };

            var response = await _session!.BrowseAsync(
                new RequestHeader(),
                null,
                0,  // 不限制返回数量
                browseDescriptionCollection,
                CancellationToken.None
            );

            var results = response.Results;
            var references = new List<ReferenceDescription>();

            if (results.Count > 0)
            {
                if (results[0].References != null)
                {
                    references.AddRange(results[0].References);
                }

                // 处理继续浏览（当结果被分页时）
                var continuationPoint = results[0].ContinuationPoint;
                while (continuationPoint != null && continuationPoint.Length > 0)
                {
                    var nextResponse = await _session!.BrowseNextAsync(
                        new RequestHeader(),
                        false,
                        new ByteStringCollection { continuationPoint },
                        CancellationToken.None
                    );

                    if (nextResponse.Results.Count > 0 && nextResponse.Results[0].References != null)
                    {
                        references.AddRange(nextResponse.Results[0].References);
                    }

                    continuationPoint = nextResponse.Results.Count > 0
                        ? nextResponse.Results[0].ContinuationPoint
                        : null;
                }
            }

            System.Diagnostics.Debug.WriteLine($"浏览节点 [{nodeId ?? "Root"}] 返回 {references.Count} 个子节点");

            return references;
        }

        /// <summary>
        /// 获取节点信息
        /// </summary>
        public async Task<OpcUaNodeInfo?> GetNodeInfoAsync(string address)
        {
            EnsureConnected();

            var nodeId = ParseNodeId(address);

            // 读取节点属性
            var attributesToRead = new ReadValueIdCollection
            {
                new ReadValueId { NodeId = nodeId, AttributeId = Attributes.DisplayName },
                new ReadValueId { NodeId = nodeId, AttributeId = Attributes.Description },
                new ReadValueId { NodeId = nodeId, AttributeId = Attributes.NodeClass },
                new ReadValueId { NodeId = nodeId, AttributeId = Attributes.DataType },
                new ReadValueId { NodeId = nodeId, AttributeId = Attributes.Value }
            };

            var response = await _session!.ReadAsync(
                new RequestHeader(),
                0,
                TimestampsToReturn.Neither,
                attributesToRead,
                CancellationToken.None
            );

            var results = response.Results;

            return new OpcUaNodeInfo
            {
                NodeId = address,
                DisplayName = results[0].Value?.ToString() ?? string.Empty,
                Description = results[1].Value?.ToString() ?? string.Empty,
                NodeClass = (NodeClass)(int)(results[2].Value ?? 0),
                DataType = results[3].Value?.ToString() ?? string.Empty,
                Value = results[4].Value
            };
        }

        #endregion

        #region 订阅功能

        /// <summary>
        /// 创建订阅
        /// </summary>
        /// <param name="config">订阅配置，null 使用默认配置</param>
        public async Task CreateSubscriptionAsync(OpcUaSubscriptionConfig? config = null)
        {
            EnsureConnected();

            lock (_subscriptionLock)
            {
                if (_subscription != null)
                    throw new InvalidOperationException("订阅已存在，请先删除现有订阅");
            }

            config ??= _config.SubscriptionConfig ?? new OpcUaSubscriptionConfig();

            _subscription = new Subscription(_session!.DefaultSubscription)
            {
                PublishingInterval = config.PublishingInterval,
                KeepAliveCount = config.KeepAliveCount,
                LifetimeCount = config.KeepAliveCount * 3,
                MaxNotificationsPerPublish = 0, // 无限制
                PublishingEnabled = true,
                Priority = 1
            };

            _session.AddSubscription(_subscription);
            await _subscription.CreateAsync();

            _isSubscriptionActive = true;
            SubscriptionStateChanged?.Invoke(this, true);

            // 启动缓冲刷新任务
            StartBufferFlushTask();

            System.Diagnostics.Debug.WriteLine($"OPC UA 订阅已创建: PublishingInterval={config.PublishingInterval}ms");
        }

        /// <summary>
        /// 添加监控项
        /// </summary>
        /// <param name="nodeIds">节点ID列表</param>
        /// <param name="config">订阅配置</param>
        /// <returns>成功添加的监控项数量</returns>
        public async Task<int> AddMonitoredItemsAsync(IEnumerable<string> nodeIds, OpcUaSubscriptionConfig? config = null)
        {
            if (_subscription == null)
                throw new InvalidOperationException("订阅不存在，请先创建订阅");

            config ??= _config.SubscriptionConfig ?? new OpcUaSubscriptionConfig();

            var newItems = new List<MonitoredItem>();
            var nodeIdList = nodeIds.ToList();

            lock (_subscriptionLock)
            {
                foreach (var nodeId in nodeIdList)
                {
                    // 跳过已存在的监控项
                    if (_monitoredItems.ContainsKey(nodeId))
                        continue;

                    var monitoredItem = new MonitoredItem(_subscription.DefaultItem)
                    {
                        StartNodeId = ParseNodeId(nodeId),
                        AttributeId = Attributes.Value,
                        DisplayName = nodeId,
                        MonitoringMode = MonitoringMode.Reporting,
                        SamplingInterval = config.SamplingInterval,
                        QueueSize = config.QueueSize,
                        DiscardOldest = config.DiscardOldest
                    };

                    // 设置死区过滤器（仅对模拟量有效）
                    if (config.DeadbandValue > 0)
                    {
                        monitoredItem.Filter = new DataChangeFilter
                        {
                            DeadbandType = (uint)DeadbandType.Absolute,
                            DeadbandValue = config.DeadbandValue,
                            Trigger = DataChangeTrigger.StatusValue
                        };
                    }

                    monitoredItem.Notification += OnMonitoredItemNotification;
                    newItems.Add(monitoredItem);
                    _monitoredItems[nodeId] = monitoredItem;
                }
            }

            if (newItems.Count > 0)
            {
                _subscription.AddItems(newItems);
                await _subscription.ApplyChangesAsync();
                System.Diagnostics.Debug.WriteLine($"已添加 {newItems.Count} 个监控项");
            }

            return newItems.Count;
        }

        /// <summary>
        /// 分批添加监控项（用于大量点位场景）
        /// </summary>
        /// <param name="nodeIds">节点ID列表</param>
        /// <param name="config">订阅配置</param>
        /// <param name="batchSize">每批数量</param>
        /// <returns>成功添加的监控项总数</returns>
        public async Task<int> AddMonitoredItemsBatchedAsync(
            IEnumerable<string> nodeIds,
            OpcUaSubscriptionConfig? config = null,
            int batchSize = 1000)
        {
            var nodeIdList = nodeIds.ToList();
            int totalAdded = 0;

            for (int i = 0; i < nodeIdList.Count; i += batchSize)
            {
                var batch = nodeIdList.Skip(i).Take(batchSize);
                totalAdded += await AddMonitoredItemsAsync(batch, config);

                // 给服务器一点处理时间
                if (i + batchSize < nodeIdList.Count)
                {
                    await Task.Delay(100);
                }
            }

            return totalAdded;
        }

        /// <summary>
        /// 移除监控项
        /// </summary>
        /// <param name="nodeIds">节点ID列表</param>
        public async Task RemoveMonitoredItemsAsync(IEnumerable<string> nodeIds)
        {
            if (_subscription == null)
                return;

            var itemsToRemove = new List<MonitoredItem>();

            lock (_subscriptionLock)
            {
                foreach (var nodeId in nodeIds)
                {
                    if (_monitoredItems.TryGetValue(nodeId, out var item))
                    {
                        item.Notification -= OnMonitoredItemNotification;
                        itemsToRemove.Add(item);
                        _monitoredItems.Remove(nodeId);
                    }
                }
            }

            if (itemsToRemove.Count > 0)
            {
                _subscription.RemoveItems(itemsToRemove);
                await _subscription.ApplyChangesAsync();
                System.Diagnostics.Debug.WriteLine($"已移除 {itemsToRemove.Count} 个监控项");
            }
        }

        /// <summary>
        /// 删除订阅
        /// </summary>
        public async Task DeleteSubscriptionAsync()
        {
            lock (_subscriptionLock)
            {
                if (_subscription == null)
                    return;
            }

            // 停止缓冲刷新任务
            StopBufferFlushTask();

            // 移除所有监控项的事件处理
            lock (_subscriptionLock)
            {
                foreach (var item in _monitoredItems.Values)
                {
                    item.Notification -= OnMonitoredItemNotification;
                }
                _monitoredItems.Clear();
            }

            try
            {
                await _subscription!.DeleteAsync(true);
                _session?.RemoveSubscription(_subscription);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"删除订阅异常: {ex.Message}");
            }

            lock (_subscriptionLock)
            {
                _subscription = null;
                _isSubscriptionActive = false;
            }

            SubscriptionStateChanged?.Invoke(this, false);
            System.Diagnostics.Debug.WriteLine("OPC UA 订阅已删除");
        }

        /// <summary>
        /// 监控项通知处理
        /// </summary>
        private void OnMonitoredItemNotification(MonitoredItem item, MonitoredItemNotificationEventArgs e)
        {
            try
            {
                foreach (var dataValue in item.DequeueValues())
                {
                    var eventArgs = new OpcUaDataChangedEventArgs
                    {
                        NodeId = item.DisplayName, // DisplayName 存储的是原始 NodeId 字符串
                        Value = dataValue.Value,
                        ServerTimestamp = dataValue.ServerTimestamp,
                        SourceTimestamp = dataValue.SourceTimestamp,
                        StatusCode = dataValue.StatusCode.Code
                    };

                    // 触发单个数据变化事件
                    DataChanged?.Invoke(this, eventArgs);

                    // 加入缓冲区用于批量推送
                    _dataChangeBuffer.Enqueue(eventArgs);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"处理监控项通知异常: {ex.Message}");
            }
        }

        /// <summary>
        /// 启动缓冲刷新任务
        /// </summary>
        private void StartBufferFlushTask()
        {
            _bufferFlushCts = new CancellationTokenSource();
            _bufferFlushTask = Task.Run(async () =>
            {
                while (!_bufferFlushCts.Token.IsCancellationRequested)
                {
                    try
                    {
                        await Task.Delay(BufferFlushIntervalMs, _bufferFlushCts.Token);
                        FlushDataChangeBuffer();
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"缓冲刷新异常: {ex.Message}");
                    }
                }
            }, _bufferFlushCts.Token);
        }

        /// <summary>
        /// 停止缓冲刷新任务
        /// </summary>
        private void StopBufferFlushTask()
        {
            _bufferFlushCts?.Cancel();
            try
            {
                _bufferFlushTask?.Wait(1000);
            }
            catch { }
            _bufferFlushCts?.Dispose();
            _bufferFlushCts = null;
        }

        /// <summary>
        /// 刷新数据变化缓冲区
        /// </summary>
        private void FlushDataChangeBuffer()
        {
            var changes = new List<OpcUaDataChangedEventArgs>();

            while (_dataChangeBuffer.TryDequeue(out var change))
            {
                changes.Add(change);
            }

            if (changes.Count > 0)
            {
                BatchDataChanged?.Invoke(this, new OpcUaBatchDataChangedEventArgs
                {
                    Changes = changes,
                    Timestamp = DateTime.Now
                });
            }
        }

        #endregion

        #region 私有辅助方法

        /// <summary>
        /// 创建应用程序配置
        /// </summary>
        private async Task<ApplicationConfiguration> CreateApplicationConfigurationAsync()
        {
            // 获取应用程序数据目录
            var appDataPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "PlcCommunication",
                "OpcUa"
            );

            // 确保目录存在
            Directory.CreateDirectory(appDataPath);
            Directory.CreateDirectory(Path.Combine(appDataPath, "pki"));
            Directory.CreateDirectory(Path.Combine(appDataPath, "pki", "own"));
            Directory.CreateDirectory(Path.Combine(appDataPath, "pki", "trusted"));
            Directory.CreateDirectory(Path.Combine(appDataPath, "pki", "issuers"));
            Directory.CreateDirectory(Path.Combine(appDataPath, "pki", "issuers", "certs"));
            Directory.CreateDirectory(Path.Combine(appDataPath, "pki", "rejected"));

            var config = new ApplicationConfiguration
            {
                ApplicationName = _config.ApplicationName,
                ApplicationType = ApplicationType.Client,
                ApplicationUri = $"urn:{System.Net.Dns.GetHostName()}:{_config.ApplicationName}",
                ProductUri = "urn:PlcCommunication.OpcUaClient",

                SecurityConfiguration = new SecurityConfiguration
                {
                    ApplicationCertificate = new CertificateIdentifier
                    {
                        StoreType = "Directory",
                        StorePath = Path.Combine(appDataPath, "pki", "own"),
                        SubjectName = $"CN={_config.ApplicationName}, O=PlcCommunication, C=CN"
                    },
                    TrustedPeerCertificates = new CertificateTrustList
                    {
                        StoreType = "Directory",
                        StorePath = Path.Combine(appDataPath, "pki", "trusted")
                    },
                    TrustedIssuerCertificates = new CertificateTrustList
                    {
                        StoreType = "Directory",
                        StorePath = Path.Combine(appDataPath, "pki", "issuers", "certs")
                    },
                    RejectedCertificateStore = new CertificateTrustList
                    {
                        StoreType = "Directory",
                        StorePath = Path.Combine(appDataPath, "pki", "rejected")
                    },
                    AutoAcceptUntrustedCertificates = true,
                    RejectSHA1SignedCertificates = false,
                    MinimumCertificateKeySize = 1024,
                    AddAppCertToTrustedStore = true
                },

                TransportConfigurations = new TransportConfigurationCollection(),
                TransportQuotas = new TransportQuotas
                {
                    OperationTimeout = _config.Timeout,
                    MaxStringLength = 1048576,
                    MaxByteStringLength = 1048576,
                    MaxArrayLength = 65535,
                    MaxMessageSize = 4194304,
                    MaxBufferSize = 65535,
                    ChannelLifetime = 300000,
                    SecurityTokenLifetime = 3600000
                },

                ClientConfiguration = new ClientConfiguration
                {
                    DefaultSessionTimeout = (int)_config.SessionTimeout,
                    MinSubscriptionLifetime = 10000
                }
            };

            // 验证配置
            await config.Validate(ApplicationType.Client);

            // 检查并创建应用程序证书
            if (await config.SecurityConfiguration.ApplicationCertificate.Find(true) == null)
            {
                System.Diagnostics.Debug.WriteLine("创建新的应用程序证书...");

                // 创建自签名证书（注意：此方法已过时但仍可用）
                #pragma warning disable CS0618
                var certificate = CertificateFactory.CreateCertificate(
                    config.SecurityConfiguration.ApplicationCertificate.StoreType,
                    config.SecurityConfiguration.ApplicationCertificate.StorePath,
                    null,
                    config.ApplicationUri,
                    config.ApplicationName,
                    config.SecurityConfiguration.ApplicationCertificate.SubjectName,
                    null,
                    2048,
                    DateTime.UtcNow.AddDays(-1),
                    60, // 有效期60个月（5年）
                    256 // SHA256
                );
                #pragma warning restore CS0618

                config.SecurityConfiguration.ApplicationCertificate.Certificate = certificate;
                System.Diagnostics.Debug.WriteLine("应用程序证书创建成功");
            }

            // 添加证书验证回调 - 自动信任所有证书
            config.CertificateValidator = new CertificateValidator();
            config.CertificateValidator.CertificateValidation += (validator, e) =>
            {
                // 自动接受所有证书（用于测试环境）
                System.Diagnostics.Debug.WriteLine($"证书验证: {e.Certificate.Subject}");
                e.Accept = true;
            };

            // 更新证书验证器
            await config.CertificateValidator.Update(config.SecurityConfiguration);

            return config;
        }

        /// <summary>
        /// 选择端点
        /// </summary>
        private async Task<EndpointDescription?> SelectEndpointAsync()
        {
            var endpoints = await DiscoverEndpointsAsync(_config.EndpointUrl);

            if (endpoints == null || endpoints.Count == 0)
                return null;

            // 根据配置选择合适的端点
            var targetSecurityMode = _config.SecurityMode switch
            {
                OpcUaSecurityMode.None => MessageSecurityMode.None,
                OpcUaSecurityMode.Sign => MessageSecurityMode.Sign,
                OpcUaSecurityMode.SignAndEncrypt => MessageSecurityMode.SignAndEncrypt,
                _ => MessageSecurityMode.None
            };

            var targetSecurityPolicy = _config.SecurityPolicy switch
            {
                OpcUaSecurityPolicy.None => SecurityPolicies.None,
                OpcUaSecurityPolicy.Basic256 => SecurityPolicies.Basic256,
                OpcUaSecurityPolicy.Basic256Sha256 => SecurityPolicies.Basic256Sha256,
                OpcUaSecurityPolicy.Aes128Sha256RsaOaep => SecurityPolicies.Aes128_Sha256_RsaOaep,
                OpcUaSecurityPolicy.Aes256Sha256RsaPss => SecurityPolicies.Aes256_Sha256_RsaPss,
                _ => SecurityPolicies.None
            };

            // 确定需要的用户身份令牌类型
            var targetTokenType = _config.AuthType switch
            {
                OpcUaAuthType.Anonymous => UserTokenType.Anonymous,
                OpcUaAuthType.UserNamePassword => UserTokenType.UserName,
                _ => UserTokenType.Anonymous
            };

            // 优先匹配完全符合的端点（安全策略 + 安全模式 + 身份验证方式）
            var endpoint = endpoints.FirstOrDefault(e =>
                e.SecurityMode == targetSecurityMode &&
                e.SecurityPolicyUri == targetSecurityPolicy &&
                e.UserIdentityTokens.Any(t => t.TokenType == targetTokenType));

            // 如果没找到完全匹配的，尝试只匹配安全设置和身份验证方式
            if (endpoint == null)
            {
                endpoint = endpoints.FirstOrDefault(e =>
                    e.SecurityMode == targetSecurityMode &&
                    e.UserIdentityTokens.Any(t => t.TokenType == targetTokenType));
            }

            // 如果还没找到，返回第一个支持目标身份验证方式的无安全端点
            if (endpoint == null)
            {
                endpoint = endpoints.FirstOrDefault(e =>
                    e.SecurityMode == MessageSecurityMode.None &&
                    e.UserIdentityTokens.Any(t => t.TokenType == targetTokenType));
            }

            // 最后的备选：返回第一个匹配身份验证方式的端点
            if (endpoint == null)
            {
                endpoint = endpoints.FirstOrDefault(e =>
                    e.UserIdentityTokens.Any(t => t.TokenType == targetTokenType));
            }

            if (endpoint != null)
            {
                System.Diagnostics.Debug.WriteLine($"选择端点: {endpoint.EndpointUrl}");
                System.Diagnostics.Debug.WriteLine($"  安全模式: {endpoint.SecurityMode}");
                System.Diagnostics.Debug.WriteLine($"  安全策略: {endpoint.SecurityPolicyUri}");
                System.Diagnostics.Debug.WriteLine($"  支持的身份验证: {string.Join(", ", endpoint.UserIdentityTokens.Select(t => t.TokenType))}");
            }

            return endpoint;
        }

        /// <summary>
        /// 发现端点
        /// </summary>
        private async Task<EndpointDescriptionCollection?> DiscoverEndpointsAsync(string endpointUrl)
        {
            var uri = new Uri(endpointUrl);

            // 处理端口：如果URI中没有指定端口，使用默认OPC UA端口4840
            var port = uri.Port > 0 ? uri.Port : 4840;
            var discoveryUrl = $"{uri.Scheme}://{uri.Host}:{port}";

            System.Diagnostics.Debug.WriteLine($"发现端点URL: {discoveryUrl}");

            using var client = DiscoveryClient.Create(new Uri(discoveryUrl));
            var endpoints = await client.GetEndpointsAsync(null);

            // 过滤出匹配的端点
            var filteredEndpoints = new EndpointDescriptionCollection();
            foreach (var endpoint in endpoints)
            {
                if (endpoint.EndpointUrl.StartsWith(uri.Scheme))
                {
                    // 替换为实际的服务器地址
                    var newEndpoint = endpoint;
                    newEndpoint.EndpointUrl = endpointUrl;
                    filteredEndpoints.Add(newEndpoint);
                }
            }

            return filteredEndpoints.Count > 0 ? filteredEndpoints : endpoints;
        }

        /// <summary>
        /// 创建用户身份
        /// </summary>
        private IUserIdentity CreateUserIdentity(EndpointDescription endpoint)
        {
            if (_config.AuthType == OpcUaAuthType.Anonymous)
            {
                return new UserIdentity(new AnonymousIdentityToken());
            }
            else if (_config.AuthType == OpcUaAuthType.UserNamePassword)
            {
                // 检查用户名和密码
                if (string.IsNullOrEmpty(_config.UserName))
                {
                    System.Diagnostics.Debug.WriteLine("警告：用户名为空！");
                    throw new InvalidOperationException("用户名不能为空");
                }

                if (string.IsNullOrEmpty(_config.Password))
                {
                    System.Diagnostics.Debug.WriteLine("警告：密码为空！");
                }

                System.Diagnostics.Debug.WriteLine($"创建用户名密码身份: 用户名='{_config.UserName}', 密码长度={_config.Password?.Length ?? 0}");

                // 从端点获取用户名密码策略
                var userNamePolicy = endpoint.UserIdentityTokens
                    .FirstOrDefault(t => t.TokenType == UserTokenType.UserName);

                if (userNamePolicy != null)
                {
                    System.Diagnostics.Debug.WriteLine($"  使用策略: PolicyId={userNamePolicy.PolicyId}, SecurityPolicyUri={userNamePolicy.SecurityPolicyUri}");
                }

                return new UserIdentity(_config.UserName, _config.Password);
            }

            return new UserIdentity(new AnonymousIdentityToken());
        }

        /// <summary>
        /// 解析 NodeId
        /// </summary>
        /// <param name="address">NodeId 字符串，如 "ns=2;s=Channel1.Device1.Tag1" 或 "ns=2;i=1001"</param>
        private NodeId ParseNodeId(string address)
        {
            if (string.IsNullOrWhiteSpace(address))
                throw new ArgumentException("地址不能为空", nameof(address));

            return NodeId.Parse(address);
        }

        /// <summary>
        /// 确保已连接
        /// </summary>
        private void EnsureConnected()
        {
            if (_session == null || !_session.Connected)
            {
                throw new InvalidOperationException("OPC UA 客户端未连接");
            }
        }

        /// <summary>
        /// 会话保活事件处理
        /// </summary>
        private void Session_KeepAlive(ISession session, KeepAliveEventArgs e)
        {
            if (ServiceResult.IsBad(e.Status))
            {
                System.Diagnostics.Debug.WriteLine($"OPC UA 连接状态异常: {e.Status}");

                // 保存当前监控的节点用于重连后恢复
                lock (_subscriptionLock)
                {
                    if (_monitoredItems.Count > 0)
                    {
                        _pendingResubscribeNodes = _monitoredItems.Keys.ToList();
                        System.Diagnostics.Debug.WriteLine($"保存 {_pendingResubscribeNodes.Count} 个待恢复的监控项");
                    }
                }

                // 标记订阅失效
                _isSubscriptionActive = false;
                SubscriptionStateChanged?.Invoke(this, false);

                ConnectionStateChanged?.Invoke(this, false);

                if (_config.AutoReconnect)
                {
                    StartReconnect();
                }
            }
        }

        /// <summary>
        /// 开始重连
        /// </summary>
        private void StartReconnect()
        {
            _reconnectCts?.Cancel();
            _reconnectCts = new CancellationTokenSource();

            Task.Run(async () =>
            {
                while (!_reconnectCts.Token.IsCancellationRequested)
                {
                    try
                    {
                        await Task.Delay(_config.ReconnectInterval, _reconnectCts.Token);

                        if (await ConnectAsync())
                        {
                            System.Diagnostics.Debug.WriteLine("OPC UA 重连成功");

                            // 恢复订阅
                            if (_pendingResubscribeNodes != null && _pendingResubscribeNodes.Count > 0)
                            {
                                try
                                {
                                    System.Diagnostics.Debug.WriteLine($"开始恢复 {_pendingResubscribeNodes.Count} 个监控项...");
                                    await CreateSubscriptionAsync(_config.SubscriptionConfig);
                                    await AddMonitoredItemsBatchedAsync(_pendingResubscribeNodes, _config.SubscriptionConfig);
                                    System.Diagnostics.Debug.WriteLine("订阅恢复成功");
                                }
                                catch (Exception ex)
                                {
                                    System.Diagnostics.Debug.WriteLine($"恢复订阅失败: {ex.Message}");
                                }
                                finally
                                {
                                    _pendingResubscribeNodes = null;
                                }
                            }

                            break;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"OPC UA 重连失败: {ex.Message}");
                    }
                }
            }, _reconnectCts.Token);
        }

        #endregion

        #region IDisposable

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
            if (_disposed) return;
            _disposed = true;

            if (disposing)
            {
                try
                {
                    _reconnectCts?.Cancel();
                    _reconnectCts?.Dispose();
                }
                catch { }

                var session = _session;
                _session = null;

                if (session != null)
                {
                    try
                    {
                        session.KeepAlive -= Session_KeepAlive;
                    }
                    catch { }

                    try
                    {
                        if (session.Connected)
                        {
                            session.Close();
                        }
                    }
                    catch { }

                    try
                    {
                        session.Dispose();
                    }
                    catch { }
                }
            }
        }

        #endregion
    }

    /// <summary>
    /// OPC UA 节点信息
    /// </summary>
    public class OpcUaNodeInfo
    {
        /// <summary>
        /// 节点 ID
        /// </summary>
        public string NodeId { get; set; } = string.Empty;

        /// <summary>
        /// 显示名称
        /// </summary>
        public string DisplayName { get; set; } = string.Empty;

        /// <summary>
        /// 描述
        /// </summary>
        public string Description { get; set; } = string.Empty;

        /// <summary>
        /// 节点类型
        /// </summary>
        public NodeClass NodeClass { get; set; }

        /// <summary>
        /// 数据类型
        /// </summary>
        public string DataType { get; set; } = string.Empty;

        /// <summary>
        /// 当前值
        /// </summary>
        public object? Value { get; set; }
    }
}
