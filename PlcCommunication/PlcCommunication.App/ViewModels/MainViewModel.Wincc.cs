using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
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
        private readonly Dictionary<int, WinccForwarderClient> _winccClients = new();

        // WinCC UI 属性 backing fields
        private WinccDeviceConfigItem? _selectedWinccDevice;
        private WinccVariable? _selectedWinccVariable;
        private string _winccDeviceName = string.Empty;
        private string _winccForwarderHost = "127.0.0.1";
        private int _winccForwarderPort = 8890;
        private string _winccVariableName = string.Empty;
        private string _winccVariableDataType = "Real";
        private string _winccVariableRemark = string.Empty;
        private bool _isWinccConnected;

        // WinCC 数据类型列表
        public string[] WinccDataTypes { get; } = { "Bit", "Byte", "Word", "DWord", "Int", "DInt", "Real", "String" };

        #region WinCC 属性

        public ObservableCollection<WinccDeviceConfigItem> WinccDevices { get; } = new();
        public ObservableCollection<WinccVariable> WinccVariables { get; } = new();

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

        #endregion

        #region WinCC 命令

        public ICommand AddWinccDeviceCommand { get; private set; } = null!;
        public ICommand DeleteWinccDeviceCommand { get; private set; } = null!;
        public ICommand ToggleWinccDeviceCommand { get; private set; } = null!;
        public ICommand AddWinccVariableCommand { get; private set; } = null!;
        public ICommand DeleteWinccVariableCommand { get; private set; } = null!;
        public ICommand WriteWinccVariableCommand { get; private set; } = null!;
        public ICommand WriteAllWinccVariablesCommand { get; private set; } = null!;
        public ICommand ImportWinccVariablesCommand { get; private set; } = null!;
        public ICommand ExportWinccVariablesCommand { get; private set; } = null!;

        private void InitializeWinccCommands()
        {
            AddWinccDeviceCommand = new RelayCommand(ExecuteAddWinccDevice, () => !string.IsNullOrWhiteSpace(WinccDeviceName) && SelectedProject != null);
            DeleteWinccDeviceCommand = new RelayCommand(ExecuteDeleteWinccDevice, () => SelectedWinccDevice != null);
            ToggleWinccDeviceCommand = new RelayCommand(ExecuteToggleWinccDevice, () => SelectedWinccDevice != null);
            AddWinccVariableCommand = new RelayCommand(ExecuteAddWinccVariable, () => SelectedWinccDevice != null && !string.IsNullOrWhiteSpace(WinccVariableName));
            DeleteWinccVariableCommand = new RelayCommand(ExecuteDeleteWinccVariable, () => SelectedWinccVariable != null);
            WriteWinccVariableCommand = new RelayCommand(ExecuteWriteWinccVariable, () => SelectedWinccVariable != null && SelectedWinccDevice != null);
            WriteAllWinccVariablesCommand = new RelayCommand(ExecuteWriteAllWinccVariables, () => SelectedWinccDevice != null && WinccVariables.Count > 0);
            ImportWinccVariablesCommand = new RelayCommand(ExecuteImportWinccVariables, () => SelectedWinccDevice != null);
            ExportWinccVariablesCommand = new RelayCommand(ExecuteExportWinccVariables, () => SelectedWinccDevice != null && WinccVariables.Count > 0);
        }

        #endregion

        #region WinCC 设备管理

        private void ExecuteAddWinccDevice()
        {
            if (SelectedProject == null || string.IsNullOrWhiteSpace(WinccDeviceName)) return;

            try
            {
                var entity = new WinccDeviceConfig
                {
                    DeviceName = WinccDeviceName,
                    ForwarderHost = WinccForwarderHost,
                    ForwarderPort = WinccForwarderPort,
                    ProjectId = SelectedProject.Id
                };

                entity.Id = _dbContext.AddWinccDeviceConfig(entity);
                WinccDevices.Add(entity.ToItem());
                WinccDeviceName = string.Empty;
                StatusMessage = $"已添加 WinCC 设备: {entity.DeviceName}";
            }
            catch (Exception ex)
            {
                StatusMessage = $"添加 WinCC 设备失败: {ex.Message}";
            }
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
            var client = new WinccForwarderClient();

            client.DataReceived += (s, packet) =>
            {
                if (packet.Type == "variables")
                {
                    UpdateUI(() => OnWinccDataReceived(device.Id, packet));
                }
            };

            client.WriteResultReceived += (s, packet) =>
            {
                UpdateUI(() =>
                {
                    var msg = packet.Success == true ? "写入成功" : $"写入失败: {packet.Message}";
                    StatusMessage = $"WinCC {msg}";
                });
            };

            client.StatusChanged += (s, msg) =>
            {
                UpdateUI(() => StatusMessage = $"[WinCC:{device.DeviceName}] {msg}");
            };

            client.Disconnected += (s, e) =>
            {
                UpdateUI(() =>
                {
                    device.IsConnected = false;
                    IsWinccConnected = false;
                });
            };

            _winccClients[device.Id] = client;

            _ = Task.Run(async () =>
            {
                bool connected = await client.ConnectAsync(device.ForwarderHost, device.ForwarderPort);
                UpdateUI(() =>
                {
                    device.IsConnected = connected;
                    IsWinccConnected = connected;
                });

                // 连接成功后同步变量列表
                if (connected)
                {
                    var variables = _dbContext.GetWinccVariablesByDeviceConfigId(device.Id);
                    if (variables.Count > 0)
                    {
                        var syncTags = variables.Select(v => new WinccSyncTag
                        {
                            Name = v.VariableName,
                            DataType = v.DataType,
                            Remark = v.Remark
                        }).ToList();

                        await client.SyncTagsAsync(syncTags);
                    }
                }
            });
        }

        private void DisconnectWinccDevice(int deviceId)
        {
            if (_winccClients.TryGetValue(deviceId, out var client))
            {
                client.Disconnect();
                client.Dispose();
                _winccClients.Remove(deviceId);
            }
        }

        private void OnWinccDataReceived(int deviceId, WinccDataPacket packet)
        {
            if (SelectedWinccDevice?.Id != deviceId) return;

            foreach (var tagData in packet.Variables)
            {
                var variable = WinccVariables.FirstOrDefault(v => v.VariableName == tagData.Name);
                if (variable != null)
                {
                    variable.CurrentValue = tagData.Value;
                    variable.LastError = null;
                }
            }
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
                StatusMessage = $"已删除 WinCC 变量: {name}";

                SyncWinccTagsIfConnected();
            }
            catch (Exception ex)
            {
                StatusMessage = $"删除变量失败: {ex.Message}";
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

                for (int row = 2; row <= rowCount; row++)
                {
                    var name = worksheet.Cells[row, 1].Text?.Trim();
                    var dataType = worksheet.Cells[row, 2].Text?.Trim();
                    var remark = worksheet.Cells[row, 3].Text?.Trim();

                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (WinccVariables.Any(v => v.VariableName == name)) continue;

                    if (string.IsNullOrWhiteSpace(dataType)) dataType = "Real";

                    var entity = new WinccVariable
                    {
                        VariableName = name,
                        DataType = dataType,
                        DeviceConfigId = SelectedWinccDevice.Id,
                        Remark = string.IsNullOrWhiteSpace(remark) ? null : remark
                    };

                    entity.Id = _dbContext.AddWinccVariable(entity);
                    WinccVariables.Add(entity);
                    importedCount++;
                }

                StatusMessage = $"已导入 {importedCount} 个 WinCC 变量（跳过已有变量）";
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
    }
}
