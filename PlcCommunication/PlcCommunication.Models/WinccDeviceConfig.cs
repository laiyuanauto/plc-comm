using System.ComponentModel;
using System.Runtime.CompilerServices;
using SqlSugar;

namespace PlcCommunication.Models
{
    /// <summary>
    /// WinCC 设备连接配置（数据库实体）
    /// </summary>
    [SugarTable("WinccDeviceConfigs")]
    public class WinccDeviceConfig
    {
        [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
        public int Id { get; set; }

        /// <summary>
        /// 设备名称
        /// </summary>
        [SugarColumn(Length = 100, IsNullable = false)]
        public string DeviceName { get; set; } = string.Empty;

        /// <summary>
        /// 转发端主机地址
        /// </summary>
        [SugarColumn(Length = 100, IsNullable = false)]
        public string ForwarderHost { get; set; } = "127.0.0.1";

        /// <summary>
        /// 转发端端口
        /// </summary>
        public int ForwarderPort { get; set; } = 8893;

        /// <summary>
        /// 采集间隔（秒）
        /// </summary>
        public int CollectionInterval { get; set; } = 3;

        /// <summary>
        /// 是否启用
        /// </summary>
        public bool IsEnabled { get; set; } = false;

        /// <summary>
        /// 所属项目ID
        /// </summary>
        public int ProjectId { get; set; }

        /// <summary>
        /// 数据库名称（用于操作员消息查询）
        /// </summary>
        [SugarColumn(Length = 100, IsNullable = true)]
        public string? DatabaseName { get; set; } = "WinccData";

        public DateTime CreateTime { get; set; } = DateTime.Now;

        [SugarColumn(IsNullable = true)]
        public DateTime? UpdateTime { get; set; }

        public WinccDeviceConfigItem ToItem()
        {
            return new WinccDeviceConfigItem
            {
                Id = Id,
                DeviceName = DeviceName,
                ForwarderHost = ForwarderHost,
                ForwarderPort = ForwarderPort,
                CollectionInterval = CollectionInterval,
                IsEnabled = IsEnabled,
                ProjectId = ProjectId,
                DatabaseName = DatabaseName ?? "WinccData"
            };
        }
    }

    /// <summary>
    /// WinCC 设备配置 UI 模型
    /// </summary>
    public class WinccDeviceConfigItem : INotifyPropertyChanged
    {
        private int _id;
        private string _deviceName = string.Empty;
        private string _forwarderHost = "127.0.0.1";
        private int _forwarderPort = 8893;
        private int _collectionInterval = 3;
        private string _databaseName = "WinccData";
        private bool _isEnabled;
        private int _projectId;
        private bool _isConnected;
        private string _connectionStatus = "未连接";

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(name);
            return true;
        }

        public int Id { get => _id; set => SetProperty(ref _id, value); }
        public string DeviceName { get => _deviceName; set => SetProperty(ref _deviceName, value); }
        public string ForwarderHost { get => _forwarderHost; set => SetProperty(ref _forwarderHost, value); }
        public int ForwarderPort { get => _forwarderPort; set => SetProperty(ref _forwarderPort, value); }
        public int CollectionInterval { get => _collectionInterval; set => SetProperty(ref _collectionInterval, value); }
        public int ProjectId { get => _projectId; set => SetProperty(ref _projectId, value); }
        public string DatabaseName { get => _databaseName; set => SetProperty(ref _databaseName, value); }

        public bool IsEnabled
        {
            get => _isEnabled;
            set
            {
                if (SetProperty(ref _isEnabled, value))
                    OnPropertyChanged(nameof(EnableButtonText));
            }
        }

        public bool IsConnected
        {
            get => _isConnected;
            set
            {
                if (SetProperty(ref _isConnected, value))
                    ConnectionStatus = value ? "已连接" : "未连接";
            }
        }

        public string ConnectionStatus
        {
            get => _connectionStatus;
            set => SetProperty(ref _connectionStatus, value);
        }

        public string EnableButtonText => IsEnabled ? "禁用" : "启用";

        public WinccDeviceConfig ToEntity()
        {
            return new WinccDeviceConfig
            {
                Id = Id,
                DeviceName = DeviceName,
                ForwarderHost = ForwarderHost,
                ForwarderPort = ForwarderPort,
                CollectionInterval = CollectionInterval,
                IsEnabled = IsEnabled,
                ProjectId = ProjectId,
                DatabaseName = DatabaseName
            };
        }
    }
}
