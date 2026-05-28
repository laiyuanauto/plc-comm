using System.ComponentModel;
using System.Runtime.CompilerServices;
using PlcCommunication.Core;
using SqlSugar;

namespace PlcCommunication.Models
{
    /// <summary>
    /// PLC连接数据库实体
    /// </summary>
    [SugarTable("PlcConnections")]
    public class PlcConnection
    {
        /// <summary>
        /// 主键ID
        /// </summary>
        [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
        public int Id { get; set; }

        /// <summary>
        /// PLC站点名（唯一）
        /// </summary>
        [SugarColumn(Length = 100, IsNullable = false)]
        public string StationName { get; set; } = string.Empty;

        /// <summary>
        /// IP地址
        /// </summary>
        [SugarColumn(Length = 50, IsNullable = false)]
        public string IpAddress { get; set; } = string.Empty;

        /// <summary>
        /// 通讯协议类型
        /// </summary>
        public ProtocolType Protocol { get; set; } = ProtocolType.S7;

        /// <summary>
        /// 机架号（S7协议使用）
        /// </summary>
        public short Rack { get; set; }

        /// <summary>
        /// 插槽号（S7协议使用）
        /// </summary>
        public short Slot { get; set; } = 1;

        /// <summary>
        /// 端口号（S7默认102，Modbus默认502）
        /// </summary>
        public int Port { get; set; } = 102;

        /// <summary>
        /// CPU类型（S7协议使用）
        /// </summary>
        public PlcCpuType CpuType { get; set; } = PlcCpuType.S71200;

        /// <summary>
        /// Modbus从站地址（Modbus协议使用）
        /// </summary>
        public byte SlaveAddress { get; set; } = 1;

        /// <summary>
        /// S7CommPlusDriver connection pool size. Default 4.
        /// </summary>
        [SugarColumn(IsNullable = true)]
        public int? S7CommPlusPoolSize { get; set; } = 4;

        /// <summary>
        /// S7COMM用户名（可选）
        /// </summary>
        [SugarColumn(Length = 100, IsNullable = true)]
        public string? S7CommUserName { get; set; }

        /// <summary>
        /// S7COMM密码（可选）
        /// </summary>
        [SugarColumn(Length = 200, IsNullable = true)]
        public string? S7CommPassword { get; set; }

        #region OPC UA 相关字段

        /// <summary>
        /// OPC UA 端点 URL（OPC UA协议使用）
        /// </summary>
        [SugarColumn(Length = 500, IsNullable = true)]
        public string? EndpointUrl { get; set; }

        /// <summary>
        /// OPC UA 安全策略
        /// </summary>
        public OpcUaSecurityPolicy SecurityPolicy { get; set; } = OpcUaSecurityPolicy.None;

        /// <summary>
        /// OPC UA 安全模式
        /// </summary>
        public OpcUaSecurityMode SecurityMode { get; set; } = OpcUaSecurityMode.None;

        /// <summary>
        /// OPC UA 认证类型
        /// </summary>
        public OpcUaAuthType AuthType { get; set; } = OpcUaAuthType.Anonymous;

        /// <summary>
        /// OPC UA 用户名
        /// </summary>
        [SugarColumn(Length = 100, IsNullable = true)]
        public string? OpcUserName { get; set; }

        /// <summary>
        /// OPC UA 密码
        /// </summary>
        [SugarColumn(Length = 200, IsNullable = true)]
        public string? OpcPassword { get; set; }

        /// <summary>
        /// OPC UA 采集模式（轮询或订阅）
        /// </summary>
        public OpcUaCollectionMode OpcUaCollectionMode { get; set; } = OpcUaCollectionMode.Polling;

        /// <summary>
        /// OPC UA 订阅发布间隔（毫秒）
        /// </summary>
        public int SubscriptionPublishingInterval { get; set; } = 1000;

        /// <summary>
        /// OPC UA 订阅采样间隔（毫秒）
        /// </summary>
        public int SubscriptionSamplingInterval { get; set; } = -1;

        /// <summary>
        /// OPC UA 订阅死区值
        /// </summary>
        public double SubscriptionDeadbandValue { get; set; } = 0;

        #endregion

        /// <summary>
        /// 是否启用（启用后自动连接并保持重连）
        /// </summary>
        public bool IsEnabled { get; set; } = false;

        /// <summary>
        /// 所属项目ID
        /// </summary>
        public int ProjectId { get; set; }

        /// <summary>
        /// 创建时间
        /// </summary>
        public DateTime CreateTime { get; set; } = DateTime.Now;

        /// <summary>
        /// 更新时间
        /// </summary>
        [SugarColumn(IsNullable = true)]
        public DateTime? UpdateTime { get; set; }

        /// <summary>
        /// 导航属性：该PLC的所有变量（不映射到数据库）
        /// </summary>
        [SugarColumn(IsIgnore = true)]
        public virtual ICollection<Variable> Variables { get; set; } = new List<Variable>();

        /// <summary>
        /// 转换为PlcConnectionItem
        /// </summary>
        public PlcConnectionItem ToItem()
        {
            return new PlcConnectionItem
            {
                Id = this.Id,
                StationName = this.StationName,
                IpAddress = this.IpAddress,
                Protocol = this.Protocol,
                Rack = this.Rack,
                Slot = this.Slot,
                Port = this.Port,
                CpuType = this.CpuType,
                SlaveAddress = this.SlaveAddress,
                S7CommPlusPoolSize = this.S7CommPlusPoolSize.GetValueOrDefault(4),
                S7CommUserName = this.S7CommUserName,
                S7CommPassword = this.S7CommPassword,
                EndpointUrl = this.EndpointUrl,
                SecurityPolicy = this.SecurityPolicy,
                SecurityMode = this.SecurityMode,
                AuthType = this.AuthType,
                OpcUserName = this.OpcUserName,
                OpcPassword = this.OpcPassword,
                OpcUaCollectionMode = this.OpcUaCollectionMode,
                SubscriptionPublishingInterval = this.SubscriptionPublishingInterval,
                SubscriptionSamplingInterval = this.SubscriptionSamplingInterval,
                SubscriptionDeadbandValue = this.SubscriptionDeadbandValue,
                IsEnabled = this.IsEnabled,
                ProjectId = this.ProjectId,
                ConnectionStatus = this.IsEnabled ? "未连接" : "已禁用"
            };
        }
    }

    /// <summary>
    /// PLC连接项模型（用于UI显示，支持属性变更通知）
    /// </summary>
    public class PlcConnectionItem : INotifyPropertyChanged
    {
        private int _id;
        private string _stationName = string.Empty;
        private string _ipAddress = string.Empty;
        private ProtocolType _protocol = ProtocolType.S7;
        private short _rack;
        private short _slot = 1;
        private int _port = 102;
        private PlcCpuType _cpuType = PlcCpuType.S71200;
        private byte _slaveAddress = 1;
        private int _s7CommPlusPoolSize = 4;
        private string? _s7CommUserName;
        private string? _s7CommPassword;
        private string? _endpointUrl;
        private OpcUaSecurityPolicy _securityPolicy = OpcUaSecurityPolicy.None;
        private OpcUaSecurityMode _securityMode = OpcUaSecurityMode.None;
        private OpcUaAuthType _authType = OpcUaAuthType.Anonymous;
        private string? _opcUserName;
        private string? _opcPassword;
        private OpcUaCollectionMode _opcUaCollectionMode = OpcUaCollectionMode.Polling;
        private int _subscriptionPublishingInterval = 1000;
        private int _subscriptionSamplingInterval = -1;
        private double _subscriptionDeadbandValue = 0;
        private bool _isEnabled;
        private int _projectId;
        private string _connectionStatus = "已禁用";
        private bool _isConnected;

        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
                return false;
            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        /// <summary>
        /// 数据库ID
        /// </summary>
        public int Id
        {
            get => _id;
            set => SetProperty(ref _id, value);
        }

        /// <summary>
        /// 站点名
        /// </summary>
        public string StationName
        {
            get => _stationName;
            set => SetProperty(ref _stationName, value);
        }

        /// <summary>
        /// IP地址
        /// </summary>
        public string IpAddress
        {
            get => _ipAddress;
            set => SetProperty(ref _ipAddress, value);
        }

        /// <summary>
        /// 通讯协议类型
        /// </summary>
        public ProtocolType Protocol
        {
            get => _protocol;
            set => SetProperty(ref _protocol, value);
        }

        /// <summary>
        /// 机架号
        /// </summary>
        public short Rack
        {
            get => _rack;
            set => SetProperty(ref _rack, value);
        }

        /// <summary>
        /// 插槽号
        /// </summary>
        public short Slot
        {
            get => _slot;
            set => SetProperty(ref _slot, value);
        }

        /// <summary>
        /// 端口号
        /// </summary>
        public int Port
        {
            get => _port;
            set => SetProperty(ref _port, value);
        }

        /// <summary>
        /// CPU类型
        /// </summary>
        public PlcCpuType CpuType
        {
            get => _cpuType;
            set => SetProperty(ref _cpuType, value);
        }

        /// <summary>
        /// Modbus从站地址
        /// </summary>
        public byte SlaveAddress
        {
            get => _slaveAddress;
            set => SetProperty(ref _slaveAddress, value);
        }

        /// <summary>
        /// S7CommPlusDriver connection pool size.
        /// </summary>
        public int S7CommPlusPoolSize
        {
            get => _s7CommPlusPoolSize;
            set => SetProperty(ref _s7CommPlusPoolSize, Math.Clamp(value <= 0 ? 4 : value, 1, 32));
        }

        /// <summary>
        /// S7COMM用户名（可选）
        /// </summary>
        public string? S7CommUserName
        {
            get => _s7CommUserName;
            set => SetProperty(ref _s7CommUserName, value);
        }

        /// <summary>
        /// S7COMM密码（可选）
        /// </summary>
        public string? S7CommPassword
        {
            get => _s7CommPassword;
            set => SetProperty(ref _s7CommPassword, value);
        }

        #region OPC UA 属性

        /// <summary>
        /// OPC UA 端点 URL
        /// </summary>
        public string? EndpointUrl
        {
            get => _endpointUrl;
            set => SetProperty(ref _endpointUrl, value);
        }

        /// <summary>
        /// OPC UA 安全策略
        /// </summary>
        public OpcUaSecurityPolicy SecurityPolicy
        {
            get => _securityPolicy;
            set => SetProperty(ref _securityPolicy, value);
        }

        /// <summary>
        /// OPC UA 安全模式
        /// </summary>
        public OpcUaSecurityMode SecurityMode
        {
            get => _securityMode;
            set => SetProperty(ref _securityMode, value);
        }

        /// <summary>
        /// OPC UA 认证类型
        /// </summary>
        public OpcUaAuthType AuthType
        {
            get => _authType;
            set => SetProperty(ref _authType, value);
        }

        /// <summary>
        /// OPC UA 用户名
        /// </summary>
        public string? OpcUserName
        {
            get => _opcUserName;
            set => SetProperty(ref _opcUserName, value);
        }

        /// <summary>
        /// OPC UA 密码
        /// </summary>
        public string? OpcPassword
        {
            get => _opcPassword;
            set => SetProperty(ref _opcPassword, value);
        }

        /// <summary>
        /// OPC UA 采集模式
        /// </summary>
        public OpcUaCollectionMode OpcUaCollectionMode
        {
            get => _opcUaCollectionMode;
            set => SetProperty(ref _opcUaCollectionMode, value);
        }

        /// <summary>
        /// OPC UA 订阅发布间隔（毫秒）
        /// </summary>
        public int SubscriptionPublishingInterval
        {
            get => _subscriptionPublishingInterval;
            set => SetProperty(ref _subscriptionPublishingInterval, value);
        }

        /// <summary>
        /// OPC UA 订阅采样间隔（毫秒）
        /// </summary>
        public int SubscriptionSamplingInterval
        {
            get => _subscriptionSamplingInterval;
            set => SetProperty(ref _subscriptionSamplingInterval, value);
        }

        /// <summary>
        /// OPC UA 订阅死区值
        /// </summary>
        public double SubscriptionDeadbandValue
        {
            get => _subscriptionDeadbandValue;
            set => SetProperty(ref _subscriptionDeadbandValue, value);
        }

        #endregion

        /// <summary>
        /// 是否启用（启用后自动连接并保持重连）
        /// </summary>
        public bool IsEnabled
        {
            get => _isEnabled;
            set
            {
                if (SetProperty(ref _isEnabled, value))
                {
                    if (!value)
                    {
                        IsConnected = false;
                        ConnectionStatus = "已禁用";
                    }
                    OnPropertyChanged(nameof(EnableButtonText));
                }
            }
        }

        /// <summary>
        /// 所属项目ID
        /// </summary>
        public int ProjectId
        {
            get => _projectId;
            set => SetProperty(ref _projectId, value);
        }

        /// <summary>
        /// 启用按钮文本
        /// </summary>
        [SugarColumn(IsIgnore = true)]
        public string EnableButtonText => IsEnabled ? "禁用" : "启用";

        /// <summary>
        /// 连接状态文本
        /// </summary>
        public string ConnectionStatus
        {
            get => _connectionStatus;
            set => SetProperty(ref _connectionStatus, value);
        }

        /// <summary>
        /// 是否已连接
        /// </summary>
        public bool IsConnected
        {
            get => _isConnected;
            set
            {
                if (SetProperty(ref _isConnected, value))
                {
                    ConnectionStatus = value ? "已连接" : "未连接";
                }
            }
        }

        /// <summary>
        /// 协议显示名称
        /// </summary>
        [SugarColumn(IsIgnore = true)]
        public string ProtocolDisplay => Protocol switch
        {
            ProtocolType.S7 => "S7",
            ProtocolType.S7COMM => "S7COMM",
            ProtocolType.ModbusTcp => "Modbus",
            ProtocolType.OpcUa => "OPC UA",
            _ => "未知"
        };

        /// <summary>
        /// 用于UI显示的地址（OPC UA显示Endpoint，其他显示IP）
        /// </summary>
        [SugarColumn(IsIgnore = true)]
        public string? AddressDisplay => Protocol == ProtocolType.OpcUa ? EndpointUrl : IpAddress;

        /// <summary>
        /// 转换为S7连接配置
        /// </summary>
        public PlcConnectionConfig ToS7Config()
        {
            return new PlcConnectionConfig
            {
                IpAddress = this.IpAddress,
                CpuType = this.CpuType,
                Rack = this.Rack,
                Slot = this.Slot
            };
        }

        /// <summary>
        /// 杞崲涓篠7COMM杩炴帴閰嶇疆
        /// </summary>
        public PlcConnectionConfig ToS7CommConfig()
        {
            var userName = string.IsNullOrWhiteSpace(this.S7CommUserName)
                ? this.OpcUserName
                : this.S7CommUserName;
            var password = string.IsNullOrWhiteSpace(this.S7CommPassword)
                ? this.OpcPassword
                : this.S7CommPassword;

            return new PlcConnectionConfig
            {
                IpAddress = this.IpAddress,
                CpuType = this.CpuType,
                Rack = this.Rack,
                Slot = this.Slot,
                UserName = userName ?? string.Empty,
                Password = password ?? string.Empty,
                S7CommPlusPoolSize = this.S7CommPlusPoolSize
            };
        }

        /// <summary>
        /// 转换为Modbus连接配置
        /// </summary>
        public ModbusConnectionConfig ToModbusConfig()
        {
            return new ModbusConnectionConfig
            {
                IpAddress = this.IpAddress,
                Port = this.Port,
                SlaveAddress = this.SlaveAddress
            };
        }

        /// <summary>
        /// 转换为OPC UA连接配置
        /// </summary>
        public OpcUaConnectionConfig ToOpcUaConfig()
        {
            // 使用端点URL，如果为空则使用IP地址和默认OPC UA端口(4840)
            var endpointUrl = string.IsNullOrWhiteSpace(this.EndpointUrl)
                ? $"opc.tcp://{this.IpAddress}:{(this.Port > 0 ? this.Port : 4840)}"
                : this.EndpointUrl;

            return new OpcUaConnectionConfig
            {
                EndpointUrl = endpointUrl,
                SecurityPolicy = this.SecurityPolicy,
                SecurityMode = this.SecurityMode,
                AuthType = this.AuthType,
                UserName = this.OpcUserName,
                Password = this.OpcPassword,
                CollectionMode = this.OpcUaCollectionMode,
                SubscriptionConfig = new OpcUaSubscriptionConfig
                {
                    PublishingInterval = this.SubscriptionPublishingInterval,
                    SamplingInterval = this.SubscriptionSamplingInterval,
                    DeadbandValue = this.SubscriptionDeadbandValue
                }
            };
        }

        /// <summary>
        /// 转换为PlcConnection实体
        /// </summary>
        public PlcConnection ToEntity()
        {
            return new PlcConnection
            {
                Id = this.Id,
                StationName = this.StationName,
                IpAddress = this.IpAddress,
                Protocol = this.Protocol,
                Rack = this.Rack,
                Slot = this.Slot,
                Port = this.Port,
                CpuType = this.CpuType,
                SlaveAddress = this.SlaveAddress,
                S7CommPlusPoolSize = this.S7CommPlusPoolSize,
                S7CommUserName = this.S7CommUserName,
                S7CommPassword = this.S7CommPassword,
                EndpointUrl = this.EndpointUrl,
                SecurityPolicy = this.SecurityPolicy,
                SecurityMode = this.SecurityMode,
                AuthType = this.AuthType,
                OpcUserName = this.OpcUserName,
                OpcPassword = this.OpcPassword,
                OpcUaCollectionMode = this.OpcUaCollectionMode,
                SubscriptionPublishingInterval = this.SubscriptionPublishingInterval,
                SubscriptionSamplingInterval = this.SubscriptionSamplingInterval,
                SubscriptionDeadbandValue = this.SubscriptionDeadbandValue,
                IsEnabled = this.IsEnabled,
                ProjectId = this.ProjectId
            };
        }
    }
}
