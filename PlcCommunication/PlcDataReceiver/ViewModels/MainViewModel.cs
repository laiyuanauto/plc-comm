using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using PlcDataReceiver.Models;
using PlcDataReceiver.Services;

namespace PlcDataReceiver.ViewModels
{
    /// <summary>
    /// 主窗口ViewModel
    /// </summary>
    public class MainViewModel : INotifyPropertyChanged, IDisposable
    {
        private readonly PlcDataClient _client;
        private string _serverHost = "127.0.0.1";
        private int _serverPort = 8888;
        private bool _isConnected;
        private string _statusMessage = "未连接";
        private DateTime _lastUpdateTime;
        private int _updateCount;

        public MainViewModel()
        {
            _client = new PlcDataClient();
            Variables = new ObservableCollection<VariableData>();

            // 订阅客户端事件
            _client.DataReceived += OnDataReceived;
            _client.Disconnected += OnDisconnected;
            _client.ErrorOccurred += OnErrorOccurred;
            _client.StatusChanged += OnStatusChanged;

            // 初始化命令
            ConnectCommand = new RelayCommand(async () => await ConnectAsync(), () => !IsConnected);
            DisconnectCommand = new RelayCommand(Disconnect, () => IsConnected);
            ClearDataCommand = new RelayCommand(ClearData);
        }

        #region Properties

        public string ServerHost
        {
            get => _serverHost;
            set { _serverHost = value; OnPropertyChanged(); }
        }

        public int ServerPort
        {
            get => _serverPort;
            set { _serverPort = value; OnPropertyChanged(); }
        }

        public bool IsConnected
        {
            get => _isConnected;
            set
            {
                _isConnected = value;
                OnPropertyChanged();
                (ConnectCommand as RelayCommand)?.RaiseCanExecuteChanged();
                (DisconnectCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }

        public string StatusMessage
        {
            get => _statusMessage;
            set { _statusMessage = value; OnPropertyChanged(); }
        }

        public DateTime LastUpdateTime
        {
            get => _lastUpdateTime;
            set { _lastUpdateTime = value; OnPropertyChanged(); OnPropertyChanged(nameof(LastUpdateTimeDisplay)); }
        }

        public string LastUpdateTimeDisplay => LastUpdateTime == default ? "N/A" : LastUpdateTime.ToString("HH:mm:ss.fff");

        public int UpdateCount
        {
            get => _updateCount;
            set { _updateCount = value; OnPropertyChanged(); }
        }

        public ObservableCollection<VariableData> Variables { get; }

        #endregion

        #region Commands

        public ICommand ConnectCommand { get; }
        public ICommand DisconnectCommand { get; }
        public ICommand ClearDataCommand { get; }

        #endregion

        #region Methods

        private async Task ConnectAsync()
        {
            var result = await _client.ConnectAsync(ServerHost, ServerPort);
            IsConnected = result;
        }

        private void Disconnect()
        {
            _client.Disconnect();
            IsConnected = false;
            StatusMessage = "已断开连接";
        }

        private void ClearData()
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                Variables.Clear();
                UpdateCount = 0;
            });
        }

        private void OnDataReceived(object? sender, DataPacket packet)
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                LastUpdateTime = packet.Timestamp;
                UpdateCount++;

                // 更新变量数据
                foreach (var newVar in packet.Variables)
                {
                    // 查找是否已存在该变量
                    var existingVar = Variables.FirstOrDefault(v =>
                        v.StationName == newVar.StationName && v.Name == newVar.Name);

                    if (existingVar != null)
                    {
                        // 更新现有变量
                        existingVar.Value = newVar.Value;
                        existingVar.Address = newVar.Address;
                        existingVar.DataType = newVar.DataType;
                        existingVar.ProjectName = newVar.ProjectName;
                        existingVar.Remark = newVar.Remark;
                    }
                    else
                    {
                        // 添加新变量
                        Variables.Add(newVar);
                    }
                }

                StatusMessage = $"已连接 - 收到 {packet.Variables.Count} 个变量 (累计更新: {UpdateCount} 次)";
            });
        }

        private void OnDisconnected(object? sender, EventArgs e)
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                IsConnected = false;
            });
        }

        private void OnErrorOccurred(object? sender, string message)
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                StatusMessage = $"错误: {message}";
            });
        }

        private void OnStatusChanged(object? sender, string message)
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                StatusMessage = message;
            });
        }

        public void Cleanup()
        {
            _client.Disconnect();
        }

        public void Dispose()
        {
            _client.Dispose();
        }

        #endregion

        #region INotifyPropertyChanged

        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        #endregion
    }

    /// <summary>
    /// 简单的命令实现
    /// </summary>
    public class RelayCommand : ICommand
    {
        private readonly Action _execute;
        private readonly Func<bool>? _canExecute;

        public RelayCommand(Action execute, Func<bool>? canExecute = null)
        {
            _execute = execute ?? throw new ArgumentNullException(nameof(execute));
            _canExecute = canExecute;
        }

        public event EventHandler? CanExecuteChanged;

        public bool CanExecute(object? parameter) => _canExecute?.Invoke() ?? true;

        public void Execute(object? parameter) => _execute();

        public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
