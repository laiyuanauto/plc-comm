using PlcCommunication.Core;
using PlcCommunication.Models;

namespace PlcCommunication.App.Services
{
    /// <summary>
    /// OPC UA 订阅管理器 - 处理订阅数据并转换为通用格式
    /// </summary>
    public class OpcUaSubscriptionManager : IDisposable
    {
        private readonly OpcUaClient _client;
        private readonly string _stationName;
        private readonly string _projectName;
        private readonly Dictionary<string, Variable> _variableMap = new();
        private readonly Dictionary<string, object?> _latestValues = new();
        private readonly object _lock = new();
        private System.Threading.Timer? _periodicPushTimer;
        private bool _disposed;

        /// <summary>
        /// 变量数据变化事件（用于推送到转发服务）
        /// </summary>
        public event EventHandler<List<VariableData>>? VariableDataChanged;

        /// <summary>
        /// UI 更新事件（用于更新 Variable.CurrentValue）
        /// </summary>
        public event EventHandler<List<(int Id, object? Value)>>? UiUpdateRequested;

        /// <summary>
        /// 构造函数
        /// </summary>
        /// <param name="client">OPC UA 客户端</param>
        /// <param name="stationName">站点名称</param>
        /// <param name="projectName">项目名称</param>
        public OpcUaSubscriptionManager(
            OpcUaClient client,
            string stationName,
            string projectName)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _stationName = stationName;
            _projectName = projectName;

            // 订阅批量数据变化事件
            _client.BatchDataChanged += OnBatchDataChanged;
        }

        /// <summary>
        /// 初始化订阅
        /// </summary>
        /// <param name="variables">要监控的变量列表</param>
        /// <param name="config">订阅配置</param>
        public async Task InitializeAsync(IEnumerable<Variable> variables, OpcUaSubscriptionConfig? config = null)
        {
            var variableList = variables.ToList();

            // 构建变量映射
            lock (_lock)
            {
                _variableMap.Clear();
                foreach (var v in variableList)
                {
                    _variableMap[v.VariableAddress] = v;
                }
            }

            // 创建订阅
            await _client.CreateSubscriptionAsync(config);

            // 添加监控项（使用分批添加）
            var nodeIds = variableList.Select(v => v.VariableAddress);
            await _client.AddMonitoredItemsBatchedAsync(nodeIds, config);

            // 启动定时推送（每秒推送所有变量，不管是否变化）
            _periodicPushTimer?.Dispose();
            _periodicPushTimer = new System.Threading.Timer(OnPeriodicPush, null, 1000, 1000);

            System.Diagnostics.Debug.WriteLine($"OpcUaSubscriptionManager 初始化完成: 站点={_stationName}, 变量数={variableList.Count}");
        }

        /// <summary>
        /// 更新变量列表（增量更新）
        /// </summary>
        /// <param name="variables">新的变量列表</param>
        /// <param name="config">订阅配置</param>
        public async Task UpdateVariablesAsync(IEnumerable<Variable> variables, OpcUaSubscriptionConfig? config = null)
        {
            var variableList = variables.ToList();
            var newAddresses = new HashSet<string>(variableList.Select(v => v.VariableAddress));

            List<string> toAdd;
            List<string> toRemove;

            lock (_lock)
            {
                var currentAddresses = new HashSet<string>(_variableMap.Keys);

                toAdd = newAddresses.Except(currentAddresses).ToList();
                toRemove = currentAddresses.Except(newAddresses).ToList();

                // 更新映射
                foreach (var addr in toRemove)
                {
                    _variableMap.Remove(addr);
                }
                foreach (var v in variableList.Where(v => toAdd.Contains(v.VariableAddress)))
                {
                    _variableMap[v.VariableAddress] = v;
                }
            }

            // 移除旧的监控项
            if (toRemove.Count > 0)
            {
                await _client.RemoveMonitoredItemsAsync(toRemove);
                System.Diagnostics.Debug.WriteLine($"移除 {toRemove.Count} 个监控项");
            }

            // 添加新的监控项
            if (toAdd.Count > 0)
            {
                await _client.AddMonitoredItemsAsync(toAdd, config);
                System.Diagnostics.Debug.WriteLine($"添加 {toAdd.Count} 个监控项");
            }
        }

        /// <summary>
        /// 停止订阅
        /// </summary>
        public async Task StopAsync()
        {
            _periodicPushTimer?.Dispose();
            _periodicPushTimer = null;

            await _client.DeleteSubscriptionAsync();

            lock (_lock)
            {
                _variableMap.Clear();
                _latestValues.Clear();
            }

            System.Diagnostics.Debug.WriteLine("OpcUaSubscriptionManager 已停止");
        }

        /// <summary>
        /// 定时推送所有变量（每秒触发，不管数据是否变化）
        /// </summary>
        private void OnPeriodicPush(object? state)
        {
            var variableDataList = new List<VariableData>();

            lock (_lock)
            {
                foreach (var kvp in _variableMap)
                {
                    var variable = kvp.Value;
                    _latestValues.TryGetValue(kvp.Key, out var value);

                    variableDataList.Add(new VariableData
                    {
                        Name = variable.VariableName,
                        Address = variable.VariableAddress,
                        DataType = variable.VariableType.ToString(),
                        Value = value,
                        StationName = _stationName,
                        ProjectName = _projectName,
                        Remark = variable.Remark ?? string.Empty
                    });
                }
            }

            if (variableDataList.Count > 0)
            {
                VariableDataChanged?.Invoke(this, variableDataList);
            }
        }

        /// <summary>
        /// 处理批量数据变化
        /// </summary>
        private void OnBatchDataChanged(object? sender, OpcUaBatchDataChangedEventArgs e)
        {
            var variableDataList = new List<VariableData>();
            var uiUpdates = new List<(int Id, object? Value)>();

            lock (_lock)
            {
                foreach (var change in e.Changes)
                {
                    // 跳过状态不好的数据
                    if (!change.IsGood)
                        continue;

                    // 查找对应的变量
                    if (!_variableMap.TryGetValue(change.NodeId, out var variable))
                        continue;

                    // 缓存最新值
                    _latestValues[change.NodeId] = change.Value;

                    // 用于 UI 更新
                    uiUpdates.Add((variable.Id, change.Value));

                    // 用于转发服务
                    variableDataList.Add(new VariableData
                    {
                        Name = variable.VariableName,
                        Address = variable.VariableAddress,
                        DataType = variable.VariableType.ToString(),
                        Value = change.Value,
                        StationName = _stationName,
                        ProjectName = _projectName,
                        Remark = variable.Remark ?? string.Empty
                    });
                }
            }

            // 触发事件
            if (uiUpdates.Count > 0)
            {
                UiUpdateRequested?.Invoke(this, uiUpdates);
            }

            if (variableDataList.Count > 0)
            {
                VariableDataChanged?.Invoke(this, variableDataList);
            }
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
            if (_disposed) return;
            _disposed = true;

            if (disposing)
            {
                _periodicPushTimer?.Dispose();
                _periodicPushTimer = null;

                _client.BatchDataChanged -= OnBatchDataChanged;

                lock (_lock)
                {
                    _variableMap.Clear();
                    _latestValues.Clear();
                }
            }
        }
    }
}
