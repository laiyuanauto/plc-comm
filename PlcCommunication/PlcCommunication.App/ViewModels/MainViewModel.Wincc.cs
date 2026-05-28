using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;
using OfficeOpenXml;
using PlcCommunication.Core;
using PlcCommunication.Models;

namespace PlcCommunication.App.ViewModels
{
    public partial class MainViewModel
    {
        // WinCC 客户端
        private readonly Dictionary<int, WinccGrpcClient> _winccClients = new();

        // WinCC 变量查找字典（O(1) 查找）
        private Dictionary<string, WinccVariable> _winccVariableLookup = new();

        // WinCC 数据缓存（设备ID → 标签名 → 标签数据）
        private readonly ConcurrentDictionary<int, ConcurrentDictionary<string, WinccTagData>> _winccDataCache = new();

        // WinCC 设备信息映射（设备ID → (设备名, 项目名)），用于定时全量推送
        private readonly ConcurrentDictionary<int, (string DeviceName, string ProjectName)> _winccDeviceInfoMap = new();

        // WinCC 定时全量推送定时器
        private System.Threading.Timer? _winccPeriodicPushTimer;
        private readonly object _winccTimerLock = new();

        // 操作员消息转发
        private CancellationTokenSource? _operatorMsgForwardCts;
        private Task? _operatorMsgForwardTask;
        private readonly ConcurrentDictionary<string, DateTime> _lastOperatorMsgTimes = new();
        private bool _isOperatorMsgForwardEnabled = true;

        // 操作员消息 UI
        private WinccDeviceConfigItem? _selectedOperatorMsgDevice;
        private DateTime? _operatorMsgStartTime;
        private DateTime? _operatorMsgEndTime;

        // WinCC UI 属性 backing fields
        private WinccDeviceConfigItem? _selectedWinccDevice;
        private WinccVariable? _selectedWinccVariable;
        private string _winccDeviceName = string.Empty;
        private string _winccForwarderHost = "127.0.0.1";
        private int _winccForwarderPort = 8893;
        private string _winccDatabaseName = "WinccData";
        private string _winccVariableName = string.Empty;
        private string _winccVariableDataType = "Real";
        private string _winccVariableRemark = string.Empty;
        private bool _isWinccConnected;
        private string _winccVariableFilterText = string.Empty;
        private bool _isEditingWinccDevice;
        private int _editingWinccDeviceId;

        // WinCC 数据类型列表
        public string[] WinccDataTypes { get; } = { "Bit", "Byte", "Word", "DWord", "Int", "DInt", "Real", "String" };

        #region WinCC 属性

        public ObservableCollection<WinccDeviceConfigItem> WinccDevices { get; } = new();
        public ObservableCollection<WinccVariable> WinccVariables { get; } = new();

        public string WinccVariableFilterText
        {
            get => _winccVariableFilterText;
            set
            {
                _winccVariableFilterText = value;
                OnPropertyChanged(nameof(WinccVariableFilterText));
                CollectionViewSource.GetDefaultView(WinccVariables).Refresh();
            }
        }

        public WinccDeviceConfigItem? SelectedWinccDevice
        {
            get => _selectedWinccDevice;
            set
            {
                if (SetProperty(ref _selectedWinccDevice, value))
                {
                    LoadWinccVariablesForDevice();
                }
            }
        }

        public WinccVariable? SelectedWinccVariable
        {
            get => _selectedWinccVariable;
            set => SetProperty(ref _selectedWinccVariable, value);
        }

        public string WinccDeviceName
        {
            get => _winccDeviceName;
            set => SetProperty(ref _winccDeviceName, value);
        }

        public string WinccForwarderHost
        {
            get => _winccForwarderHost;
            set => SetProperty(ref _winccForwarderHost, value);
        }

        public int WinccForwarderPort
        {
            get => _winccForwarderPort;
            set => SetProperty(ref _winccForwarderPort, value);
        }

        public string WinccDatabaseName
        {
            get => _winccDatabaseName;
            set => SetProperty(ref _winccDatabaseName, value);
        }

        public string WinccVariableName
        {
            get => _winccVariableName;
            set => SetProperty(ref _winccVariableName, value);
        }

        public string WinccVariableDataType
        {
            get => _winccVariableDataType;
            set => SetProperty(ref _winccVariableDataType, value);
        }

        public string WinccVariableRemark
        {
            get => _winccVariableRemark;
            set => SetProperty(ref _winccVariableRemark, value);
        }

        public bool IsWinccConnected
        {
            get => _isWinccConnected;
            set => SetProperty(ref _isWinccConnected, value);
        }

        public bool IsEditingWinccDevice
        {
            get => _isEditingWinccDevice;
            set
            {
                SetProperty(ref _isEditingWinccDevice, value);
                OnPropertyChanged(nameof(WinccDeviceFormHeader));
                OnPropertyChanged(nameof(WinccDeviceFormButtonText));
            }
        }

        public string WinccDeviceFormHeader => _isEditingWinccDevice ? "编辑 WinCC 设备" : "添加 WinCC 设备";
        public string WinccDeviceFormButtonText => _isEditingWinccDevice ? "保存修改" : "添加设备";

        #endregion

        #region 操作员消息属性

        public ObservableCollection<OperatorMessage> OperatorMessages { get; } = new();
        public ObservableCollection<WinccDeviceConfigItem> OperatorMsgDevices { get; } = new();

        public WinccDeviceConfigItem? SelectedOperatorMsgDevice
        {
            get => _selectedOperatorMsgDevice;
            set => SetProperty(ref _selectedOperatorMsgDevice, value);
        }

        public DateTime? OperatorMsgStartTime
        {
            get => _operatorMsgStartTime;
            set => SetProperty(ref _operatorMsgStartTime, value);
        }

        public DateTime? OperatorMsgEndTime
        {
            get => _operatorMsgEndTime;
            set => SetProperty(ref _operatorMsgEndTime, value);
        }

        public bool IsOperatorMsgForwardEnabled
        {
            get => _isOperatorMsgForwardEnabled;
            set
            {
                if (SetProperty(ref _isOperatorMsgForwardEnabled, value))
                {
                    if (value && _mqttForwardService.IsConnected)
                        StartOperatorMsgForward();
                    else if (!value)
                        StopOperatorMsgForward();
                }
            }
        }

        #endregion

        #region WinCC 命令

        public ICommand AddWinccDeviceCommand { get; private set; } = null!;
        public ICommand EditWinccDeviceCommand { get; private set; } = null!;
        public ICommand CancelEditWinccDeviceCommand { get; private set; } = null!;
        public ICommand DeleteWinccDeviceCommand { get; private set; } = null!;
        public ICommand ToggleWinccDeviceCommand { get; private set; } = null!;
        public ICommand AddWinccVariableCommand { get; private set; } = null!;
        public ICommand DeleteWinccVariableCommand { get; private set; } = null!;
        public ICommand DeleteAllWinccVariablesCommand { get; private set; } = null!;
        public ICommand SaveWinccVariableCommand { get; private set; } = null!;
        public ICommand EditWinccVariableCommand { get; private set; } = null!;
        public ICommand WriteWinccVariableCommand { get; private set; } = null!;
        public ICommand WriteAllWinccVariablesCommand { get; private set; } = null!;
        public ICommand ImportWinccVariablesCommand { get; private set; } = null!;
        public ICommand ExportWinccVariablesCommand { get; private set; } = null!;
        public ICommand QueryOperatorMessagesCommand { get; private set; } = null!;
        public ICommand RefreshOperatorMessagesCommand { get; private set; } = null!;

        private void InitializeWinccCommands()
        {
            AddWinccDeviceCommand = new RelayCommand(ExecuteAddOrSaveWinccDevice, () => !string.IsNullOrWhiteSpace(WinccDeviceName) && (SelectedProject != null || _isEditingWinccDevice));
            EditWinccDeviceCommand = new RelayCommand(ExecuteEditWinccDevice, () => SelectedWinccDevice != null);
            CancelEditWinccDeviceCommand = new RelayCommand(ExecuteCancelEditWinccDevice, () => _isEditingWinccDevice);
            DeleteWinccDeviceCommand = new RelayCommand(ExecuteDeleteWinccDevice, () => SelectedWinccDevice != null);
            ToggleWinccDeviceCommand = new RelayCommand(ExecuteToggleWinccDevice, () => SelectedWinccDevice != null);
            AddWinccVariableCommand = new RelayCommand(ExecuteAddWinccVariable, () => SelectedWinccDevice != null && !string.IsNullOrWhiteSpace(WinccVariableName));
            DeleteWinccVariableCommand = new RelayCommand(ExecuteDeleteWinccVariable, () => SelectedWinccVariable != null);
            DeleteAllWinccVariablesCommand = new RelayCommand(ExecuteDeleteAllWinccVariables, () => SelectedWinccDevice != null && WinccVariables.Count > 0);
            SaveWinccVariableCommand = new RelayCommand(ExecuteSaveWinccVariable, () => SelectedWinccVariable != null);
            EditWinccVariableCommand = new RelayCommand(ExecuteEditWinccVariable, () => SelectedWinccVariable != null);
            WriteWinccVariableCommand = new RelayCommand(ExecuteWriteWinccVariable, () => SelectedWinccVariable != null && SelectedWinccDevice != null);
            WriteAllWinccVariablesCommand = new RelayCommand(ExecuteWriteAllWinccVariables, () => SelectedWinccDevice != null && WinccVariables.Count > 0);
            ImportWinccVariablesCommand = new RelayCommand(ExecuteImportWinccVariables, () => SelectedWinccDevice != null);
            ExportWinccVariablesCommand = new RelayCommand(ExecuteExportWinccVariables, () => SelectedWinccDevice != null && WinccVariables.Count > 0);
            QueryOperatorMessagesCommand = new RelayCommand(ExecuteQueryOperatorMessages, () => OperatorMsgStartTime.HasValue && OperatorMsgEndTime.HasValue);
            RefreshOperatorMessagesCommand = new RelayCommand(ExecuteRefreshOperatorMessages);

            // 设置 WinCC 变量过滤器
            CollectionViewSource.GetDefaultView(WinccVariables).Filter = obj =>
            {
                if (string.IsNullOrWhiteSpace(_winccVariableFilterText))
                    return true;
                if (obj is WinccVariable v)
                {
                    if (v.VariableName?.Contains(_winccVariableFilterText, StringComparison.OrdinalIgnoreCase) == true)
                        return true;
                    return v.Remark?.Contains(_winccVariableFilterText, StringComparison.OrdinalIgnoreCase) ?? false;
                }
                return true;
            };
        }

        #endregion

        #region WinCC 设备管理

        private void ExecuteAddOrSaveWinccDevice()
        {
            if (_isEditingWinccDevice)
            {
                ExecuteSaveWinccDevice();
                return;
            }

            if (SelectedProject == null || string.IsNullOrWhiteSpace(WinccDeviceName)) return;

            try
            {
                var entity = new WinccDeviceConfig
                {
                    DeviceName = WinccDeviceName,
                    ForwarderHost = WinccForwarderHost,
                    ForwarderPort = WinccForwarderPort,
                    ProjectId = SelectedProject.Id,
                    DatabaseName = string.IsNullOrWhiteSpace(WinccDatabaseName) ? "WinccData" : WinccDatabaseName
                };

                entity.Id = _dbContext.AddWinccDeviceConfig(entity);
                WinccDevices.Add(entity.ToItem());
                ClearWinccDeviceForm();
                LoadOperatorMsgDevices();
                StatusMessage = $"已添加 WinCC 设备: {entity.DeviceName}";
            }
            catch (Exception ex)
            {
                StatusMessage = $"添加 WinCC 设备失败: {ex.Message}";
            }
        }

        private void ExecuteEditWinccDevice()
        {
            if (SelectedWinccDevice == null) return;

            _editingWinccDeviceId = SelectedWinccDevice.Id;
            WinccDeviceName = SelectedWinccDevice.DeviceName;
            WinccForwarderHost = SelectedWinccDevice.ForwarderHost;
            WinccForwarderPort = SelectedWinccDevice.ForwarderPort;
            WinccDatabaseName = SelectedWinccDevice.DatabaseName;
            IsEditingWinccDevice = true;
        }

        private void ExecuteSaveWinccDevice()
        {
            var item = WinccDevices.FirstOrDefault(d => d.Id == _editingWinccDeviceId);
            if (item == null) return;

            try
            {
                item.DeviceName = WinccDeviceName;
                item.ForwarderHost = WinccForwarderHost;
                item.ForwarderPort = WinccForwarderPort;
                item.DatabaseName = string.IsNullOrWhiteSpace(WinccDatabaseName) ? "WinccData" : WinccDatabaseName;

                var entity = item.ToEntity();
                entity.UpdateTime = DateTime.Now;
                _dbContext.UpdateWinccDeviceConfig(entity);

                LoadOperatorMsgDevices();
                StatusMessage = $"已保存 WinCC 设备修改: {WinccDeviceName}";
                IsEditingWinccDevice = false;
                ClearWinccDeviceForm();
            }
            catch (Exception ex)
            {
                StatusMessage = $"保存 WinCC 设备失败: {ex.Message}";
            }
        }

        private void ExecuteCancelEditWinccDevice()
        {
            IsEditingWinccDevice = false;
            ClearWinccDeviceForm();
        }

        private void ClearWinccDeviceForm()
        {
            WinccDeviceName = string.Empty;
            WinccForwarderHost = "127.0.0.1";
            WinccForwarderPort = 8893;
            WinccDatabaseName = "WinccData";
        }

        private void ExecuteDeleteWinccDevice()
        {
            if (SelectedWinccDevice == null) return;

            var result = MessageBox.Show($"确定删除 WinCC 设备 '{SelectedWinccDevice.DeviceName}' 及其所有变量？",
                "确认删除", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (result == MessageBoxResult.Yes)
            {
                try
                {
                    DisconnectWinccDevice(SelectedWinccDevice.Id);
                    _dbContext.DeleteWinccDeviceConfig(SelectedWinccDevice.Id);
                    var name = SelectedWinccDevice.DeviceName;
                    WinccDevices.Remove(SelectedWinccDevice);
                    WinccVariables.Clear();
                    LoadOperatorMsgDevices();
                    StatusMessage = $"已删除 WinCC 设备: {name}";
                }
                catch (Exception ex)
                {
                    StatusMessage = $"删除失败: {ex.Message}";
                }
            }
        }

        private void ExecuteToggleWinccDevice()
        {
            if (SelectedWinccDevice == null) return;

            bool newEnabled = !SelectedWinccDevice.IsEnabled;
            SelectedWinccDevice.IsEnabled = newEnabled;

            var device = SelectedWinccDevice;

            if (newEnabled)
            {
                StatusMessage = $"已启用: {device.DeviceName}，正在连接...";
            }
            else
            {
                StatusMessage = $"已禁用: {device.DeviceName}";
            }

            _ = Task.Run(() =>
            {
                try
                {
                    var entity = device.ToEntity();
                    _dbContext.UpdateWinccDeviceConfig(entity);
                }
                catch (Exception ex)
                {
                    UpdateUI(() => StatusMessage = $"保存状态失败: {ex.Message}");
                }

                if (newEnabled)
                {
                    ConnectWinccDevice(device);
                }
                else
                {
                    DisconnectWinccDevice(device.Id);
                    UpdateUI(() => device.IsConnected = false);
                }
            });
        }

        private void ConnectWinccDevice(WinccDeviceConfigItem device)
        {
            var client = new WinccGrpcClient();

            // 收到数据 → 更新缓存和 UI
            client.DataReceived += (s, packet) =>
            {
                if (packet.Type == "variables")
                {
                    UpdateWinccCacheAndForward(device, packet);
                    UpdateUI(() =>
                    {
                        StatusMessage = $"[WinCC:{device.DeviceName}] 收到 {packet.Variables.Count} 个变量数据";
                        OnWinccDataReceived(device.Id, packet);
                    });
                }
            };

            // 写入结果
            client.WriteResultReceived += (s, packet) =>
            {
                UpdateUI(() =>
                {
                    var msg = packet.Success == true ? "写入成功" : $"写入失败: {packet.Message}";
                    StatusMessage = $"WinCC {msg}";
                });
            };

            // 状态信息显示
            client.StatusChanged += (s, msg) =>
            {
                UpdateUI(() => StatusMessage = $"[WinCC:{device.DeviceName}] {msg}");
            };

            // 连接成功（首次连接或重连均触发）
            client.Connected += (s, e) =>
            {
                UpdateUI(() =>
                {
                    device.IsConnected = true;
                    UpdateWinccConnectionStatus();
                });
                EnsureWinccPeriodicPushStarted();
            };

            // 连接断开
            client.Disconnected += (s, e) =>
            {
                UpdateUI(() =>
                {
                    device.IsConnected = false;
                    UpdateWinccConnectionStatus();
                });
            };

            _winccClients[device.Id] = client;

            // 记录设备信息映射（用于定时全量推送）
            var projectName = Projects.FirstOrDefault(p => p.Id == device.ProjectId)?.ProjectName ?? string.Empty;
            _winccDeviceInfoMap[device.Id] = (device.DeviceName, projectName);

            // 构建初始变量列表，随连接一起发送给服务端
            var initVariables = _dbContext.GetWinccVariablesByDeviceConfigId(device.Id);
            var initSyncTags = initVariables.Select(v => new WinccSyncTag
            {
                Name = v.VariableName,
                DataType = v.DataType,
                Remark = v.Remark
            }).ToList();

            // 初始化数据缓存
            var initCache = _winccDataCache.GetOrAdd(device.Id, _ => new ConcurrentDictionary<string, WinccTagData>());
            initCache.Clear();
            foreach (var v in initVariables)
            {
                initCache[v.VariableName] = new WinccTagData
                {
                    Name = v.VariableName,
                    DataType = v.DataType,
                    Value = null,
                    Remark = v.Remark ?? string.Empty
                };
            }

            // 启动连接（Connected/Disconnected 事件驱动 UI 状态更新）
            _ = client.ConnectAsync(device.ForwarderHost, device.ForwarderPort, initSyncTags);
        }

        private void DisconnectWinccDevice(int deviceId)
        {
            if (_winccClients.TryGetValue(deviceId, out var client))
            {
                client.Disconnect();
                client.Dispose();
                _winccClients.Remove(deviceId);
            }
            _winccDataCache.TryRemove(deviceId, out _);
            _winccDeviceInfoMap.TryRemove(deviceId, out _);

            // 如果没有连接的 WinCC 设备了，停止定时推送
            if (_winccClients.Count == 0)
            {
                lock (_winccTimerLock)
                {
                    _winccPeriodicPushTimer?.Dispose();
                    _winccPeriodicPushTimer = null;
                }
            }
        }

        /// <summary>
        /// 确保 WinCC 定时全量推送已启动
        /// </summary>
        private void EnsureWinccPeriodicPushStarted()
        {
            lock (_winccTimerLock)
            {
                if (_winccPeriodicPushTimer != null) return;
                _winccPeriodicPushTimer = new System.Threading.Timer(OnWinccPeriodicPush, null, 1000, 1000);
            }
        }

        /// <summary>
        /// WinCC 定时全量推送（每秒触发，推送所有 WinCC 设备的所有缓存变量）
        /// </summary>
        private void OnWinccPeriodicPush(object? state)
        {
            try
            {
                foreach (var kvp in _winccDataCache)
                {
                    var deviceId = kvp.Key;
                    var cache = kvp.Value;

                    if (cache.IsEmpty) continue;
                    if (!_winccDeviceInfoMap.TryGetValue(deviceId, out var deviceInfo)) continue;

                    var variableDataList = cache.Values.Select(tag => new VariableData
                    {
                        Name = tag.Name,
                        Address = tag.Name,
                        DataType = tag.DataType,
                        Value = tag.Value,
                        StationName = deviceInfo.DeviceName,
                        ProjectName = deviceInfo.ProjectName,
                        Remark = tag.Remark
                    }).ToList();

                    if (variableDataList.Count == 0) continue;

                    _forwardService.PushData(variableDataList);
                    _wsForwardService.PushData(variableDataList);
                    if (_mqttForwardService.IsConnected)
                    {
                        _mqttForwardService.PushData(variableDataList);
                    }
                    if (_influxDbService.IsRunning)
                    {
                        _influxDbService.PushData(variableDataList);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"WinCC 定时全量推送异常: {ex.Message}");
            }
        }

        private void OnWinccDataReceived(int deviceId, WinccDataPacket packet)
        {
            if (SelectedWinccDevice?.Id != deviceId) return;

            foreach (var tagData in packet.Variables)
            {
                if (_winccVariableLookup.TryGetValue(tagData.Name, out var variable))
                {
                    variable.CurrentValue = tagData.Value;
                    variable.LastError = null;
                }
            }
        }

        /// <summary>
        /// 更新 WinCC 数据缓存（仅更新缓存，转发由定时器统一处理）
        /// </summary>
        private void UpdateWinccCacheAndForward(WinccDeviceConfigItem device, WinccDataPacket packet)
        {
            if (!_winccDataCache.TryGetValue(device.Id, out var cache))
                return;

            foreach (var tag in packet.Variables)
            {
                cache[tag.Name] = tag;
            }
        }

        private void RebuildWinccVariableLookup()
        {
            _winccVariableLookup = WinccVariables.ToDictionary(v => v.VariableName, v => v);
        }

        /// <summary>
        /// 根据所有 WinCC 客户端的实际连接状态更新全局连接标志
        /// </summary>
        private void UpdateWinccConnectionStatus()
        {
            IsWinccConnected = _winccClients.Values.Any(c => c.IsConnected);
        }

        #endregion

        #region WinCC 变量管理

        private void LoadWinccVariablesForDevice()
        {
            WinccVariables.Clear();
            if (SelectedWinccDevice == null) return;

            try
            {
                var variables = _dbContext.GetWinccVariablesByDeviceConfigId(SelectedWinccDevice.Id);
                foreach (var v in variables)
                {
                    WinccVariables.Add(v);
                }
                RebuildWinccVariableLookup();
            }
            catch (Exception ex)
            {
                StatusMessage = $"加载 WinCC 变量失败: {ex.Message}";
            }
        }

        private void ExecuteAddWinccVariable()
        {
            if (SelectedWinccDevice == null || string.IsNullOrWhiteSpace(WinccVariableName)) return;

            // 检查重复
            if (WinccVariables.Any(v => v.VariableName == WinccVariableName))
            {
                StatusMessage = $"变量 '{WinccVariableName}' 已存在";
                return;
            }

            try
            {
                var entity = new WinccVariable
                {
                    VariableName = WinccVariableName,
                    DataType = WinccVariableDataType,
                    DeviceConfigId = SelectedWinccDevice.Id,
                    Remark = string.IsNullOrWhiteSpace(WinccVariableRemark) ? null : WinccVariableRemark
                };

                entity.Id = _dbContext.AddWinccVariable(entity);
                WinccVariables.Add(entity);
                RebuildWinccVariableLookup();
                WinccVariableName = string.Empty;
                WinccVariableRemark = string.Empty;
                StatusMessage = $"已添加 WinCC 变量: {entity.VariableName}";

                // 如果已连接，同步变量列表
                SyncWinccTagsIfConnected();
            }
            catch (Exception ex)
            {
                StatusMessage = $"添加变量失败: {ex.Message}";
            }
        }

        private void ExecuteDeleteWinccVariable()
        {
            if (SelectedWinccVariable == null) return;

            try
            {
                _dbContext.DeleteWinccVariable(SelectedWinccVariable.Id);
                var name = SelectedWinccVariable.VariableName;
                WinccVariables.Remove(SelectedWinccVariable);
                RebuildWinccVariableLookup();
                StatusMessage = $"已删除 WinCC 变量: {name}";

                SyncWinccTagsIfConnected();
            }
            catch (Exception ex)
            {
                StatusMessage = $"删除变量失败: {ex.Message}";
            }
        }

        private void ExecuteSaveWinccVariable()
        {
            if (SelectedWinccVariable == null) return;

            try
            {
                SelectedWinccVariable.UpdateTime = DateTime.Now;
                _dbContext.UpdateWinccVariable(SelectedWinccVariable);
                RebuildWinccVariableLookup();
                SyncWinccTagsIfConnected();
                StatusMessage = $"已保存 WinCC 变量修改: {SelectedWinccVariable.VariableName}";
            }
            catch (Exception ex)
            {
                StatusMessage = $"保存 WinCC 变量失败: {ex.Message}";
            }
        }

        private void ExecuteEditWinccVariable()
        {
            if (SelectedWinccVariable == null) return;

            var dialog = new EditVariableDialog(SelectedWinccVariable)
            {
                Owner = Application.Current.MainWindow
            };

            if (dialog.ShowDialog() == true)
            {
                try
                {
                    SelectedWinccVariable.UpdateTime = DateTime.Now;
                    _dbContext.UpdateWinccVariable(SelectedWinccVariable);
                    RebuildWinccVariableLookup();
                    SyncWinccTagsIfConnected();
                    StatusMessage = $"已保存 WinCC 变量修改: {SelectedWinccVariable.VariableName}";
                }
                catch (Exception ex)
                {
                    StatusMessage = $"保存 WinCC 变量失败: {ex.Message}";
                }
            }
        }

        private void ExecuteDeleteAllWinccVariables()
        {
            if (SelectedWinccDevice == null || WinccVariables.Count == 0) return;

            var result = MessageBox.Show(
                $"确定删除设备 '{SelectedWinccDevice.DeviceName}' 下的所有 {WinccVariables.Count} 个变量？",
                "确认删除全部", MessageBoxButton.YesNo, MessageBoxImage.Exclamation);

            if (result != MessageBoxResult.Yes) return;

            try
            {
                int count = _dbContext.DeleteWinccVariablesByDeviceConfigId(SelectedWinccDevice.Id);
                WinccVariables.Clear();
                RebuildWinccVariableLookup();
                StatusMessage = $"已删除 {count} 个 WinCC 变量";
                SyncWinccTagsIfConnected();
            }
            catch (Exception ex)
            {
                StatusMessage = $"删除全部变量失败: {ex.Message}";
            }
        }

        private void ExecuteWriteWinccVariable()
        {
            if (SelectedWinccVariable == null || SelectedWinccDevice == null) return;

            if (!_winccClients.TryGetValue(SelectedWinccDevice.Id, out var client) || !client.IsConnected)
            {
                StatusMessage = "WinCC 未连接，无法写入";
                return;
            }

            if (string.IsNullOrWhiteSpace(SelectedWinccVariable.WriteValue))
            {
                StatusMessage = "请先在「写入值」列输入要写入的值";
                return;
            }

            var tagName = SelectedWinccVariable.VariableName;
            var writeValue = ConvertWinccWriteValue(SelectedWinccVariable.WriteValue, SelectedWinccVariable.DataType);
            if (writeValue == null)
            {
                StatusMessage = $"值格式错误，无法转换为 {SelectedWinccVariable.DataType} 类型";
                return;
            }

            _ = Task.Run(async () =>
            {
                bool sent = await client.WriteTagAsync(tagName, writeValue);
                UpdateUI(() =>
                {
                    if (sent)
                    {
                        StatusMessage = $"已发送写入请求: {tagName} = {writeValue}";
                        SelectedWinccVariable.WriteValue = null;
                    }
                    else
                    {
                        StatusMessage = "发送写入请求失败";
                    }
                });
            });
        }

        private void ExecuteWriteAllWinccVariables()
        {
            if (SelectedWinccDevice == null) return;

            if (!_winccClients.TryGetValue(SelectedWinccDevice.Id, out var client) || !client.IsConnected)
            {
                StatusMessage = "WinCC 未连接，无法写入";
                return;
            }

            var variablesToWrite = WinccVariables
                .Where(v => !string.IsNullOrWhiteSpace(v.WriteValue))
                .ToList();

            if (variablesToWrite.Count == 0)
            {
                StatusMessage = "没有可写入的变量值，请在「写入值」列输入值";
                return;
            }

            _ = Task.Run(async () =>
            {
                int successCount = 0;
                foreach (var v in variablesToWrite)
                {
                    var writeValue = ConvertWinccWriteValue(v.WriteValue!, v.DataType);
                    if (writeValue == null) continue;

                    bool sent = await client.WriteTagAsync(v.VariableName, writeValue);
                    if (sent)
                    {
                        successCount++;
                        UpdateUI(() => v.WriteValue = null);
                    }
                }
                UpdateUI(() =>
                {
                    StatusMessage = $"已发送 {successCount}/{variablesToWrite.Count} 个 WinCC 变量写入请求";
                });
            });
        }

        /// <summary>
        /// 将用户输入的字符串值根据数据类型转换为正确的类型
        /// </summary>
        private static object? ConvertWinccWriteValue(string input, string dataType)
        {
            try
            {
                return dataType switch
                {
                    "Bit" => input == "1" || input.Equals("true", StringComparison.OrdinalIgnoreCase),
                    "Byte" => byte.Parse(input),
                    "Word" => ushort.Parse(input),
                    "DWord" => uint.Parse(input),
                    "Int" => short.Parse(input),
                    "DInt" => int.Parse(input),
                    "Real" => float.Parse(input),
                    "String" => input,
                    _ => input
                };
            }
            catch
            {
                return null;
            }
        }

        private void SyncWinccTagsIfConnected()
        {
            if (SelectedWinccDevice == null) return;
            if (!_winccClients.TryGetValue(SelectedWinccDevice.Id, out var client) || !client.IsConnected) return;

            var syncTags = WinccVariables.Select(v => new WinccSyncTag
            {
                Name = v.VariableName,
                DataType = v.DataType,
                Remark = v.Remark
            }).ToList();

            _ = client.SyncTagsAsync(syncTags);
        }

        #endregion

        #region WinCC Excel 导入导出

        private void ExecuteImportWinccVariables()
        {
            if (SelectedWinccDevice == null) return;

            var dialog = new OpenFileDialog
            {
                Filter = "Excel文件|*.xlsx",
                Title = "选择 WinCC 变量文件"
            };

            if (dialog.ShowDialog() != true) return;

            try
            {
                using var package = new ExcelPackage(new FileInfo(dialog.FileName));
                var worksheet = package.Workbook.Worksheets[0];
                int rowCount = worksheet.Dimension?.Rows ?? 0;
                int importedCount = 0;
                int overwrittenCount = 0;
                var existingWinccVars = WinccVariables.ToDictionary(v => v.VariableName, v => v);

                for (int row = 2; row <= rowCount; row++)
                {
                    var name = worksheet.Cells[row, 1].Text?.Trim();
                    var dataType = worksheet.Cells[row, 2].Text?.Trim();
                    var remark = worksheet.Cells[row, 3].Text?.Trim();

                    if (string.IsNullOrWhiteSpace(name)) continue;

                    if (string.IsNullOrWhiteSpace(dataType)) dataType = "Real";

                    if (existingWinccVars.TryGetValue(name, out var existingVar))
                    {
                        existingVar.DataType = dataType;
                        existingVar.Remark = string.IsNullOrWhiteSpace(remark) ? null : remark;
                        _dbContext.UpdateWinccVariable(existingVar);
                        overwrittenCount++;
                    }
                    else
                    {
                        var entity = new WinccVariable
                        {
                            VariableName = name,
                            DataType = dataType,
                            DeviceConfigId = SelectedWinccDevice.Id,
                            Remark = string.IsNullOrWhiteSpace(remark) ? null : remark
                        };

                        entity.Id = _dbContext.AddWinccVariable(entity);
                        WinccVariables.Add(entity);
                        existingWinccVars[name] = entity;
                        importedCount++;
                    }
                }

                RebuildWinccVariableLookup();
                StatusMessage = overwrittenCount > 0
                    ? $"已导入 {importedCount} 个 WinCC 变量，覆盖 {overwrittenCount} 个同名变量"
                    : $"已导入 {importedCount} 个 WinCC 变量";
                SyncWinccTagsIfConnected();
            }
            catch (Exception ex)
            {
                StatusMessage = $"导入失败: {ex.Message}";
            }
        }

        private void ExecuteExportWinccVariables()
        {
            if (SelectedWinccDevice == null) return;

            var dialog = new SaveFileDialog
            {
                Filter = "Excel文件|*.xlsx",
                FileName = $"WinCC变量_{SelectedWinccDevice.DeviceName}_{DateTime.Now:yyyyMMdd}.xlsx"
            };

            if (dialog.ShowDialog() != true) return;

            try
            {
                using var package = new ExcelPackage();
                var worksheet = package.Workbook.Worksheets.Add("WinCC变量");

                worksheet.Cells[1, 1].Value = "变量名";
                worksheet.Cells[1, 2].Value = "数据类型";
                worksheet.Cells[1, 3].Value = "备注";

                for (int i = 0; i < WinccVariables.Count; i++)
                {
                    var v = WinccVariables[i];
                    worksheet.Cells[i + 2, 1].Value = v.VariableName;
                    worksheet.Cells[i + 2, 2].Value = v.DataType;
                    worksheet.Cells[i + 2, 3].Value = v.Remark;
                }

                worksheet.Cells.AutoFitColumns();
                package.SaveAs(new FileInfo(dialog.FileName));
                StatusMessage = $"已导出 {WinccVariables.Count} 个 WinCC 变量";
            }
            catch (Exception ex)
            {
                StatusMessage = $"导出失败: {ex.Message}";
            }
        }

        #endregion

        #region WinCC 项目加载

        /// <summary>
        /// 加载选中项目的 WinCC 设备列表
        /// </summary>
        private void LoadWinccDevicesForProject(int projectId)
        {
            WinccDevices.Clear();
            WinccVariables.Clear();

            try
            {
                var devices = _dbContext.GetWinccDeviceConfigsByProjectId(projectId);
                foreach (var d in devices)
                {
                    WinccDevices.Add(d.ToItem());
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"加载 WinCC 设备失败: {ex.Message}";
            }
        }

        /// <summary>
        /// 启动已启用的 WinCC 设备连接
        /// </summary>
        private void StartEnabledWinccDevices()
        {
            var allConfigs = _dbContext.GetAllWinccDeviceConfigs();
            foreach (var config in allConfigs.Where(c => c.IsEnabled))
            {
                ConnectWinccDevice(config.ToItem());
            }
        }

        #endregion

        #region 操作员消息管理

        private void LoadOperatorMsgDevices()
        {
            OperatorMsgDevices.Clear();
            try
            {
                foreach (var config in _dbContext.GetAllWinccDeviceConfigs())
                {
                    OperatorMsgDevices.Add(config.ToItem());
                }
                if (OperatorMsgDevices.Count > 0)
                {
                    SelectedOperatorMsgDevice = OperatorMsgDevices[0];
                }
            }
            catch
            {
            }
        }

        private void StartOperatorMsgForward()
        {
            if (_operatorMsgForwardTask == null || _operatorMsgForwardTask.IsCompleted)
            {
                _lastOperatorMsgTimes.Clear();
                _operatorMsgForwardCts = new CancellationTokenSource();
                _operatorMsgForwardTask = Task.Run(() => OperatorMsgForwardLoopAsync(_operatorMsgForwardCts.Token));
                StatusMessage = "操作消息 MQTT 转发已启动（全部站点）";
            }
        }

        private void StopOperatorMsgForward()
        {
            _operatorMsgForwardCts?.Cancel();
            _operatorMsgForwardCts = null;
            _operatorMsgForwardTask = null;
        }

        private async Task OperatorMsgForwardLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(5000, ct);

                    if (!_mqttForwardService.IsConnected)
                        continue;

                    foreach (var config in _dbContext.GetAllWinccDeviceConfigs())
                    {
                        if (ct.IsCancellationRequested) break;

                        string dbName = config.DatabaseName ?? "WinccData";
                        var lastTime = _lastOperatorMsgTimes.GetOrAdd(dbName, _ => DateTime.Now);

                        List<OperatorMessage> messages;
                        try
                        {
                            messages = _dbContext.GetOperatorMessagesAfterTime(lastTime, dbName);
                        }
                        catch
                        {
                            continue;
                        }

                        if (messages.Count == 0) continue;

                        var maxTime = messages.Max(m => m.MsgDateTime);
                        if (maxTime.HasValue)
                        {
                            _lastOperatorMsgTimes[dbName] = maxTime.Value;
                        }

                        var msgDataList = messages.Select(m => new OperatorMessageData
                        {
                            Id = m.Id,
                            Counter = m.Counter,
                            MsgNr = m.MsgNr,
                            State = m.State,
                            StateText = m.StateText,
                            DateTime = m.MsgDateTime,
                            Text1 = m.Text1,
                            Text2 = m.Text2,
                            Text3 = m.Text3,
                            Classname = m.Classname,
                            Typename = m.Typename,
                            Priority = m.Priority
                        }).ToList();

                        _mqttForwardService.PushOperatorMessages(msgDataList);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                }
            }
        }

        private void ExecuteRefreshOperatorMessages()
        {
            try
            {
                string databaseName = SelectedOperatorMsgDevice?.DatabaseName ?? "WinccData";
                string deviceName = SelectedOperatorMsgDevice?.DeviceName ?? "默认";
                StatusMessage = $"正在加载操作消息（{deviceName}）...";

                OperatorMessages.Clear();
                var messages = _dbContext.GetAllOperatorMessages(databaseName);
                foreach (var msg in messages)
                {
                    OperatorMessages.Add(msg);
                }
                StatusMessage = $"已加载 {messages.Count} 条操作消息（{deviceName}）";
            }
            catch (Exception ex)
            {
                StatusMessage = $"加载操作消息失败: {ex.Message}";
            }
        }

        private void ExecuteQueryOperatorMessages()
        {
            if (!OperatorMsgStartTime.HasValue || !OperatorMsgEndTime.HasValue)
            {
                StatusMessage = "请选择起始时间和结束时间";
                return;
            }

            if (OperatorMsgStartTime.Value > OperatorMsgEndTime.Value)
            {
                StatusMessage = "起始时间不能大于结束时间";
                return;
            }

            try
            {
                string databaseName = SelectedOperatorMsgDevice?.DatabaseName ?? "WinccData";
                string deviceName = SelectedOperatorMsgDevice?.DeviceName ?? "默认";
                StatusMessage = $"正在查询操作消息（{deviceName}）...";

                OperatorMessages.Clear();
                var messages = _dbContext.GetOperatorMessagesByDateRange(
                    OperatorMsgStartTime.Value, OperatorMsgEndTime.Value, databaseName);
                foreach (var msg in messages)
                {
                    OperatorMessages.Add(msg);
                }
                StatusMessage = $"查询到 {messages.Count} 条操作消息（{deviceName}，{OperatorMsgStartTime.Value:yyyy-MM-dd HH:mm} ~ {OperatorMsgEndTime.Value:yyyy-MM-dd HH:mm}）";
            }
            catch (Exception ex)
            {
                StatusMessage = $"查询操作消息失败: {ex.Message}";
            }
        }

        #endregion
    }
}
