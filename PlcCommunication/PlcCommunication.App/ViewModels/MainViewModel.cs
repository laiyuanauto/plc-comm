using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using OfficeOpenXml;
using PlcCommunication.Core;
using PlcCommunication.Models;
using PlcCommunication.App.Services;

namespace PlcCommunication.App.ViewModels
{
    /// <summary>
    /// 主窗口ViewModel
    /// </summary>
    public partial class MainViewModel : INotifyPropertyChanged
    {
        private readonly Dictionary<string, Thread> _plcThreads = new();
        private readonly Dictionary<string, IPlcClient> _plcClients = new();
        private readonly Dictionary<string, CancellationTokenSource> _cancellationTokenSources = new();
        private readonly Dictionary<string, OpcUaSubscriptionManager> _subscriptionManagers = new();
        private readonly DbContext _dbContext = DbContext.Instance;

        // 数据转发服务
        private readonly DataForwardService _forwardService = new();
        private readonly WebSocketForwardService _wsForwardService = new();
        private readonly MqttForwardService _mqttForwardService = new();
        private CancellationTokenSource? _forwardCts;
        private Task? _forwardTask;

        // 高性能批量采集缓存
        private Dictionary<string, List<Variable>> _variableCache = new();
        private Dictionary<string, string> _stationProjectMap = new();  // 站点名 -> 项目名
        private Dictionary<int, Variable> _variableIndex = new();  // 变量ID -> UI变量对象
        private DateTime _cacheExpiry = DateTime.MinValue;
        private readonly object _cacheLock = new();
        private const int CacheRefreshSeconds = 30;  // 缓存刷新间隔

        private string _stationName = string.Empty;
        private string _ipAddress = string.Empty;
        private ProtocolType _protocol = ProtocolType.S7;
        private short _rack = 0;
        private short _slot = 1;
        private int _port = 102;
        private PlcCpuType _cpuType = PlcCpuType.S71200;
        private byte _slaveAddress = 1;

        // OPC UA 相关字段
        private string _endpointUrl = "opc.tcp://localhost:4840";
        private OpcUaSecurityPolicy _securityPolicy = OpcUaSecurityPolicy.None;
        private OpcUaSecurityMode _securityMode = OpcUaSecurityMode.None;
        private OpcUaAuthType _authType = OpcUaAuthType.Anonymous;
        private string _opcUserName = string.Empty;
        private string _opcPassword = string.Empty;
        private OpcUaCollectionMode _opcUaCollectionMode = OpcUaCollectionMode.Polling;
        private int _subscriptionPublishingInterval = 1000;
        private int _subscriptionSamplingInterval = -1;
        private double _subscriptionDeadbandValue = 0;

        private PlcConnectionItem? _selectedPlc;
        private Variable? _selectedVariable;
        private string _statusMessage = "就绪";

        // 变量输入属性
        private string _variableName = string.Empty;
        private string _variableAddress = string.Empty;
        private PlcDataType _variableType = PlcDataType.Bit;
        private string _variableRemark = string.Empty;

        // 数据转发服务属性
        private bool _isForwardServiceRunning;
        private int _forwardPort = 8888;
        private int _forwardClientCount;
        private int _forwardInterval = 1000;

        // WebSocket 转发服务属性
        private bool _isWsForwardServiceRunning;
        private int _wsForwardPort = 8889;
        private int _wsForwardClientCount;

        // MQTT 转发服务属性
        private bool _isMqttServiceRunning;
        private bool _isMqttConnected;
        private string _mqttBrokerAddress = "localhost";
        private int _mqttBrokerPort = 1883;
        private bool _mqttUseAuthentication;
        private string _mqttUsername = string.Empty;
        private string _mqttPassword = string.Empty;
        private bool _mqttUseTls;
        private bool _mqttAllowUntrustedCertificates;

        // 项目管理属性
        private ProjectItem? _selectedProject;
        private string _newProjectName = string.Empty;

        public event PropertyChangedEventHandler? PropertyChanged;

        public MainViewModel()
        {
            Projects = new ObservableCollection<ProjectItem>();
            PlcConnections = new ObservableCollection<PlcConnectionItem>();
            Variables = new ObservableCollection<Variable>();

            // 项目命令
            AddProjectCommand = new RelayCommand(ExecuteAddProject, CanExecuteAddProject);
            DeleteProjectCommand = new RelayCommand(ExecuteDeleteProject, CanExecuteDeleteProject);
            ToggleProjectForwardCommand = new RelayCommand(ExecuteToggleProjectForward, CanExecuteToggleProjectForward);

            AddPlcCommand = new RelayCommand(ExecuteAddPlc, CanExecuteAddPlc);
            DeletePlcCommand = new RelayCommand(ExecuteDeletePlc, CanExecuteDeletePlc);
            TogglePlcEnableCommand = new RelayCommand(ExecuteTogglePlcEnable, CanExecuteTogglePlcEnable);

            AddVariableCommand = new RelayCommand(ExecuteAddVariable, CanExecuteAddVariable);
            DeleteVariableCommand = new RelayCommand(ExecuteDeleteVariable, CanExecuteDeleteVariable);
            ReadVariableCommand = new RelayCommand(ExecuteReadVariable, CanExecuteReadVariable);
            ReadAllVariablesCommand = new RelayCommand(ExecuteReadAllVariables, CanExecuteReadAllVariables);
            WriteVariableCommand = new RelayCommand(ExecuteWriteVariable, CanExecuteWriteVariable);
            WriteAllVariablesCommand = new RelayCommand(ExecuteWriteAllVariables, CanExecuteWriteAllVariables);
            ImportVariablesCommand = new RelayCommand(ExecuteImportVariables, CanExecuteImportVariables);
            ExportVariablesCommand = new RelayCommand(ExecuteExportVariables, CanExecuteExportVariables);

            // 数据转发服务命令
            StartForwardServiceCommand = new RelayCommand(ExecuteStartForwardService, CanExecuteStartForwardService);
            StopForwardServiceCommand = new RelayCommand(ExecuteStopForwardService, CanExecuteStopForwardService);

            // WebSocket 转发服务命令
            StartWsForwardServiceCommand = new RelayCommand(ExecuteStartWsForwardService, CanExecuteStartWsForwardService);
            StopWsForwardServiceCommand = new RelayCommand(ExecuteStopWsForwardService, CanExecuteStopWsForwardService);

            // MQTT 转发服务命令
            StartMqttServiceCommand = new RelayCommand(ExecuteStartMqttService, CanExecuteStartMqttService);
            StopMqttServiceCommand = new RelayCommand(ExecuteStopMqttService, CanExecuteStopMqttService);

            // OPC UA 节点浏览命令
            BrowseOpcUaNodesCommand = new RelayCommand(ExecuteBrowseOpcUaNodes, CanExecuteBrowseOpcUaNodes);

            // WinCC 命令初始化
            InitializeWinccCommands();

            // 设置EPPlus许可证（非商业用途）
            ExcelPackage.LicenseContext = OfficeOpenXml.LicenseContext.NonCommercial;

            // 注册转发服务事件
            _forwardService.StatusChanged += (s, msg) => UpdateUI(() => StatusMessage = msg);
            _forwardService.ClientConnected += (s, clientId) => UpdateUI(() => ForwardClientCount = _forwardService.ClientCount);
            _forwardService.ClientDisconnected += (s, clientId) => UpdateUI(() => ForwardClientCount = _forwardService.ClientCount);
            _forwardService.WriteRequested += OnWriteRequested;

            // 注册 WebSocket 转发服务事件
            _wsForwardService.StatusChanged += (s, msg) => UpdateUI(() => StatusMessage = msg);
            _wsForwardService.ClientConnected += (s, clientId) => UpdateUI(() => WsForwardClientCount = _wsForwardService.ClientCount);
            _wsForwardService.ClientDisconnected += (s, clientId) => UpdateUI(() => WsForwardClientCount = _wsForwardService.ClientCount);
            _wsForwardService.WriteRequested += OnWriteRequested;

            // 注册 MQTT 转发服务事件
            _mqttForwardService.StatusChanged += (s, msg) => UpdateUI(() => StatusMessage = msg);
            _mqttForwardService.ErrorOccurred += (s, msg) => UpdateUI(() => StatusMessage = $"MQTT 错误: {msg}");
            _mqttForwardService.Connected += (s, e) => UpdateUI(() => IsMqttConnected = true);
            _mqttForwardService.Disconnected += (s, e) => UpdateUI(() => IsMqttConnected = false);
            _mqttForwardService.WriteRequested += OnWriteRequested;

            // 从数据库加载项目
            LoadProjectsFromDb();

            // 启动已启用的PLC连接
            StartEnabledPlcConnections();

            // 启动已启用的WinCC设备连接
            StartEnabledWinccDevices();
        }

        /// <summary>
        /// 从数据库加载项目
        /// </summary>
        private void LoadProjectsFromDb()
        {
            try
            {
                var projects = _dbContext.GetAllProjects();
                foreach (var project in projects)
                {
                    Projects.Add(project.ToItem());
                }
                StatusMessage = $"已加载 {projects.Count} 个项目";
            }
            catch (Exception ex)
            {
                StatusMessage = $"加载项目失败: {ex.Message}";
            }
        }

        /// <summary>
        /// 启动所有已启用的PLC连接
        /// </summary>
        private void StartEnabledPlcConnections()
        {
            var allPlcConnections = _dbContext.GetAllPlcConnections();
            foreach (var conn in allPlcConnections.Where(p => p.IsEnabled))
            {
                var plcItem = conn.ToItem();
                StartPlcCommunication(plcItem);
            }
        }

        /// <summary>
        /// 从数据库加载PLC连接（根据选中的项目）
        /// </summary>
        private void LoadPlcConnectionsForProject()
        {
            PlcConnections.Clear();
            Variables.Clear();

            if (SelectedProject == null) return;

            try
            {
                var connections = _dbContext.GetPlcConnectionsByProjectId(SelectedProject.Id);
                foreach (var conn in connections)
                {
                    var item = conn.ToItem();
                    // 检查是否已在运行中（保持连接状态）
                    if (_plcClients.ContainsKey(item.StationName))
                    {
                        item.IsConnected = _plcClients[item.StationName].IsConnected;
                        item.ConnectionStatus = item.IsConnected ? "已连接" : (item.IsEnabled ? "未连接" : "已禁用");
                    }
                    PlcConnections.Add(item);
                }
                StatusMessage = $"已加载项目 [{SelectedProject.ProjectName}] 的 {connections.Count} 个PLC站点";
            }
            catch (Exception ex)
            {
                StatusMessage = $"加载PLC数据失败: {ex.Message}";
            }
        }

        #region Properties

        public ObservableCollection<ProjectItem> Projects { get; }
        public ObservableCollection<PlcConnectionItem> PlcConnections { get; }
        public ObservableCollection<Variable> Variables { get; }
        public Array CpuTypes => Enum.GetValues(typeof(PlcCpuType));
        public Array DataTypes => Enum.GetValues(typeof(PlcDataType));
        public Array ProtocolTypes => Enum.GetValues(typeof(ProtocolType));

        // OPC UA 枚举集合
        public Array SecurityPolicies => Enum.GetValues(typeof(OpcUaSecurityPolicy));
        public Array SecurityModes => Enum.GetValues(typeof(OpcUaSecurityMode));
        public Array AuthTypes => Enum.GetValues(typeof(OpcUaAuthType));
        public Array CollectionModes => Enum.GetValues(typeof(OpcUaCollectionMode));

        // 项目属性
        public ProjectItem? SelectedProject
        {
            get => _selectedProject;
            set
            {
                _selectedProject = value;
                OnPropertyChanged();
                LoadPlcConnectionsForProject();
                if (value != null)
                    LoadWinccDevicesForProject(value.Id);
            }
        }

        public string NewProjectName
        {
            get => _newProjectName;
            set { _newProjectName = value; OnPropertyChanged(); }
        }

        public string StationName
        {
            get => _stationName;
            set { _stationName = value; OnPropertyChanged(); }
        }

        public string IpAddress
        {
            get => _ipAddress;
            set { _ipAddress = value; OnPropertyChanged(); }
        }

        public ProtocolType Protocol
        {
            get => _protocol;
            set
            {
                _protocol = value;
                OnPropertyChanged();
                // 根据协议类型更新默认端口
                Port = value switch
                {
                    ProtocolType.S7 => 102,
                    ProtocolType.ModbusTcp => 502,
                    ProtocolType.OpcUa => 4840,
                    _ => 102
                };
            }
        }

        public short Rack
        {
            get => _rack;
            set { _rack = value; OnPropertyChanged(); }
        }

        public short Slot
        {
            get => _slot;
            set { _slot = value; OnPropertyChanged(); }
        }

        public int Port
        {
            get => _port;
            set { _port = value; OnPropertyChanged(); }
        }

        public PlcCpuType CpuType
        {
            get => _cpuType;
            set { _cpuType = value; OnPropertyChanged(); }
        }

        public byte SlaveAddress
        {
            get => _slaveAddress;
            set { _slaveAddress = value; OnPropertyChanged(); }
        }

        // OPC UA 属性
        public string EndpointUrl
        {
            get => _endpointUrl;
            set { _endpointUrl = value; OnPropertyChanged(); }
        }

        public OpcUaSecurityPolicy SecurityPolicy
        {
            get => _securityPolicy;
            set { _securityPolicy = value; OnPropertyChanged(); }
        }

        public OpcUaSecurityMode SecurityMode
        {
            get => _securityMode;
            set { _securityMode = value; OnPropertyChanged(); }
        }

        public OpcUaAuthType AuthType
        {
            get => _authType;
            set { _authType = value; OnPropertyChanged(); }
        }

        public string OpcUserName
        {
            get => _opcUserName;
            set { _opcUserName = value; OnPropertyChanged(); }
        }

        public string OpcPassword
        {
            get => _opcPassword;
            set { _opcPassword = value; OnPropertyChanged(); }
        }

        public OpcUaCollectionMode OpcUaCollectionMode
        {
            get => _opcUaCollectionMode;
            set { _opcUaCollectionMode = value; OnPropertyChanged(); }
        }

        public int SubscriptionPublishingInterval
        {
            get => _subscriptionPublishingInterval;
            set { _subscriptionPublishingInterval = value; OnPropertyChanged(); }
        }

        public int SubscriptionSamplingInterval
        {
            get => _subscriptionSamplingInterval;
            set { _subscriptionSamplingInterval = value; OnPropertyChanged(); }
        }

        public double SubscriptionDeadbandValue
        {
            get => _subscriptionDeadbandValue;
            set { _subscriptionDeadbandValue = value; OnPropertyChanged(); }
        }

        public PlcConnectionItem? SelectedPlc
        {
            get => _selectedPlc;
            set
            {
                _selectedPlc = value;
                OnPropertyChanged();
                LoadVariablesForPlc();
            }
        }

        public Variable? SelectedVariable
        {
            get => _selectedVariable;
            set { _selectedVariable = value; OnPropertyChanged(); }
        }

        public string StatusMessage
        {
            get => _statusMessage;
            set { _statusMessage = value; OnPropertyChanged(); }
        }

        // 变量输入属性
        public string VariableName
        {
            get => _variableName;
            set { _variableName = value; OnPropertyChanged(); }
        }

        public string VariableAddress
        {
            get => _variableAddress;
            set { _variableAddress = value; OnPropertyChanged(); }
        }

        public PlcDataType VariableType
        {
            get => _variableType;
            set { _variableType = value; OnPropertyChanged(); }
        }

        public string VariableRemark
        {
            get => _variableRemark;
            set { _variableRemark = value; OnPropertyChanged(); }
        }

        // 数据转发服务属性
        public bool IsForwardServiceRunning
        {
            get => _isForwardServiceRunning;
            set { _isForwardServiceRunning = value; OnPropertyChanged(); }
        }

        public int ForwardPort
        {
            get => _forwardPort;
            set { _forwardPort = value; OnPropertyChanged(); }
        }

        public int ForwardClientCount
        {
            get => _forwardClientCount;
            set { _forwardClientCount = value; OnPropertyChanged(); }
        }

        public int ForwardInterval
        {
            get => _forwardInterval;
            set { _forwardInterval = value; OnPropertyChanged(); }
        }

        // WebSocket 转发服务属性
        public bool IsWsForwardServiceRunning
        {
            get => _isWsForwardServiceRunning;
            set { _isWsForwardServiceRunning = value; OnPropertyChanged(); }
        }

        public int WsForwardPort
        {
            get => _wsForwardPort;
            set { _wsForwardPort = value; OnPropertyChanged(); }
        }

        public int WsForwardClientCount
        {
            get => _wsForwardClientCount;
            set { _wsForwardClientCount = value; OnPropertyChanged(); }
        }

        // MQTT 转发服务属性
        public bool IsMqttServiceRunning
        {
            get => _isMqttServiceRunning;
            set { _isMqttServiceRunning = value; OnPropertyChanged(); }
        }

        public bool IsMqttConnected
        {
            get => _isMqttConnected;
            set { _isMqttConnected = value; OnPropertyChanged(); }
        }

        public string MqttBrokerAddress
        {
            get => _mqttBrokerAddress;
            set { _mqttBrokerAddress = value; OnPropertyChanged(); }
        }

        public int MqttBrokerPort
        {
            get => _mqttBrokerPort;
            set { _mqttBrokerPort = value; OnPropertyChanged(); }
        }

        public bool MqttUseAuthentication
        {
            get => _mqttUseAuthentication;
            set { _mqttUseAuthentication = value; OnPropertyChanged(); }
        }

        public string MqttUsername
        {
            get => _mqttUsername;
            set { _mqttUsername = value; OnPropertyChanged(); }
        }

        public string MqttPassword
        {
            get => _mqttPassword;
            set { _mqttPassword = value; OnPropertyChanged(); }
        }

        public bool MqttUseTls
        {
            get => _mqttUseTls;
            set
            {
                if (_mqttUseTls != value)
                {
                    _mqttUseTls = value;
                    OnPropertyChanged();
                    // 自动切换默认端口
                    if (value && MqttBrokerPort == 1883)
                    {
                        MqttBrokerPort = 8883;
                    }
                    else if (!value && MqttBrokerPort == 8883)
                    {
                        MqttBrokerPort = 1883;
                    }
                }
            }
        }

        public bool MqttAllowUntrustedCertificates
        {
            get => _mqttAllowUntrustedCertificates;
            set { _mqttAllowUntrustedCertificates = value; OnPropertyChanged(); }
        }

        #endregion

        #region Commands

        public ICommand AddPlcCommand { get; }
        public ICommand DeletePlcCommand { get; }
        public ICommand TogglePlcEnableCommand { get; }
        public ICommand AddVariableCommand { get; }
        public ICommand DeleteVariableCommand { get; }
        public ICommand ReadVariableCommand { get; }
        public ICommand ReadAllVariablesCommand { get; }
        public ICommand WriteVariableCommand { get; }
        public ICommand WriteAllVariablesCommand { get; }
        public ICommand ImportVariablesCommand { get; }
        public ICommand ExportVariablesCommand { get; }

        // 数据转发服务命令
        public ICommand StartForwardServiceCommand { get; }
        public ICommand StopForwardServiceCommand { get; }

        // WebSocket 转发服务命令
        public ICommand StartWsForwardServiceCommand { get; }
        public ICommand StopWsForwardServiceCommand { get; }

        // MQTT 转发服务命令
        public ICommand StartMqttServiceCommand { get; }
        public ICommand StopMqttServiceCommand { get; }

        // 项目管理命令
        public ICommand AddProjectCommand { get; }
        public ICommand DeleteProjectCommand { get; }
        public ICommand ToggleProjectForwardCommand { get; }

        // OPC UA 节点浏览命令
        public ICommand BrowseOpcUaNodesCommand { get; }

        #endregion

        #region Project Operations

        private bool CanExecuteAddProject() => !string.IsNullOrWhiteSpace(NewProjectName);

        private void ExecuteAddProject()
        {
            if (Projects.Any(p => p.ProjectName == NewProjectName))
            {
                MessageBox.Show("项目名已存在！", "错误", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                var project = new Project
                {
                    ProjectName = NewProjectName,
                    IsForwardEnabled = true
                };

                int id = _dbContext.AddProject(project);
                project.Id = id;

                var item = project.ToItem();
                Projects.Add(item);
                SelectedProject = item;
                StatusMessage = $"已创建项目: {NewProjectName}";

                // 清空输入
                NewProjectName = string.Empty;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"创建项目失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private bool CanExecuteDeleteProject() => SelectedProject != null;

        private void ExecuteDeleteProject()
        {
            if (SelectedProject == null) return;

            var result = MessageBox.Show($"确定要删除项目 [{SelectedProject.ProjectName}] 吗？\n这将同时删除该项目下的所有PLC站点和变量。", "确认删除",
                MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (result == MessageBoxResult.Yes)
            {
                try
                {
                    // 停止该项目下所有PLC的连接
                    var plcConnections = _dbContext.GetPlcConnectionsByProjectId(SelectedProject.Id);
                    foreach (var plc in plcConnections)
                    {
                        StopPlcCommunication(plc.StationName);
                    }

                    // 从数据库删除
                    _dbContext.DeleteProject(SelectedProject.Id);

                    var name = SelectedProject.ProjectName;
                    Projects.Remove(SelectedProject);
                    SelectedProject = Projects.FirstOrDefault();
                    StatusMessage = $"已删除项目: {name}";
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"删除项目失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private bool CanExecuteToggleProjectForward() => SelectedProject != null;

        private void ExecuteToggleProjectForward()
        {
            if (SelectedProject == null) return;

            // 切换转发状态
            SelectedProject.IsForwardEnabled = !SelectedProject.IsForwardEnabled;

            // 保存到数据库
            try
            {
                var entity = SelectedProject.ToEntity();
                _dbContext.UpdateProject(entity);
                StatusMessage = SelectedProject.IsForwardEnabled
                    ? $"已启用项目 [{SelectedProject.ProjectName}] 的数据转发"
                    : $"已停止项目 [{SelectedProject.ProjectName}] 的数据转发";
            }
            catch (Exception ex)
            {
                StatusMessage = $"保存状态失败: {ex.Message}";
            }
        }

        #endregion

        #region PLC Operations

        private bool CanExecuteAddPlc()
        {
            if (SelectedProject == null || string.IsNullOrWhiteSpace(StationName))
                return false;

            // OPC UA 协议需要 EndpointUrl，其他协议需要 IpAddress
            if (Protocol == ProtocolType.OpcUa)
                return !string.IsNullOrWhiteSpace(EndpointUrl);
            else
                return !string.IsNullOrWhiteSpace(IpAddress);
        }

        private void ExecuteAddPlc()
        {
            if (SelectedProject == null)
            {
                MessageBox.Show("请先选择一个项目！", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (PlcConnections.Any(p => p.StationName == StationName))
            {
                MessageBox.Show("站点名已存在！", "错误", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                // 创建实体并保存到数据库
                var plcConnection = new PlcConnection
                {
                    StationName = StationName,
                    IpAddress = IpAddress,
                    Protocol = Protocol,
                    Rack = Rack,
                    Slot = Slot,
                    Port = Port,
                    CpuType = CpuType,
                    SlaveAddress = SlaveAddress,
                    // OPC UA 相关字段
                    EndpointUrl = EndpointUrl,
                    SecurityPolicy = SecurityPolicy,
                    SecurityMode = SecurityMode,
                    AuthType = AuthType,
                    OpcUserName = OpcUserName,
                    OpcPassword = OpcPassword,
                    // OPC UA 订阅配置
                    OpcUaCollectionMode = OpcUaCollectionMode,
                    SubscriptionPublishingInterval = SubscriptionPublishingInterval,
                    SubscriptionSamplingInterval = SubscriptionSamplingInterval,
                    SubscriptionDeadbandValue = SubscriptionDeadbandValue,
                    ProjectId = SelectedProject.Id
                };

                int id = _dbContext.AddPlcConnection(plcConnection);
                plcConnection.Id = id;

                // 添加到UI列表
                PlcConnections.Add(plcConnection.ToItem());
                var protocolName = Protocol switch
                {
                    ProtocolType.S7 => "S7",
                    ProtocolType.ModbusTcp => "Modbus",
                    ProtocolType.OpcUa => "OPC UA",
                    _ => "未知"
                };
                StatusMessage = $"已添加{protocolName}站点: {StationName}";

                // 清空输入
                StationName = string.Empty;
                IpAddress = string.Empty;
                Rack = 0;
                Slot = 1;
                SlaveAddress = 1;
                EndpointUrl = "opc.tcp://localhost:4840";
                SecurityPolicy = OpcUaSecurityPolicy.None;
                SecurityMode = OpcUaSecurityMode.None;
                AuthType = OpcUaAuthType.Anonymous;
                OpcUserName = string.Empty;
                OpcPassword = string.Empty;
                OpcUaCollectionMode = OpcUaCollectionMode.Polling;
                SubscriptionPublishingInterval = 1000;
                SubscriptionSamplingInterval = -1;
                SubscriptionDeadbandValue = 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"添加PLC失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private bool CanExecuteDeletePlc() => SelectedPlc != null;

        private void ExecuteDeletePlc()
        {
            if (SelectedPlc == null) return;

            var result = MessageBox.Show($"确定要删除 {SelectedPlc.StationName} 吗？\n这将同时删除该站点的所有变量。", "确认删除",
                MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (result == MessageBoxResult.Yes)
            {
                try
                {
                    // 先断开连接
                    StopPlcCommunication(SelectedPlc.StationName);

                    // 从数据库删除
                    _dbContext.DeletePlcConnectionByStationName(SelectedPlc.StationName);

                    var name = SelectedPlc.StationName;
                    PlcConnections.Remove(SelectedPlc);
                    Variables.Clear();
                    StatusMessage = $"已删除PLC: {name}";
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"删除PLC失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private bool CanExecuteTogglePlcEnable() => SelectedPlc != null;

        private void ExecuteTogglePlcEnable()
        {
            if (SelectedPlc == null) return;

            // 立即切换 UI 状态，避免卡顿
            bool newEnabled = !SelectedPlc.IsEnabled;
            SelectedPlc.IsEnabled = newEnabled;

            var plc = SelectedPlc;
            var stationName = plc.StationName;

            if (newEnabled)
            {
                StatusMessage = $"已启用: {stationName}，正在连接...";
            }
            else
            {
                StatusMessage = $"已禁用: {stationName}";
            }

            // 异步执行耗时操作，不阻塞 UI 线程
            _ = Task.Run(async () =>
            {
                // 保存到数据库
                try
                {
                    var entity = plc.ToEntity();
                    _dbContext.UpdatePlcConnection(entity);
                }
                catch (Exception ex)
                {
                    UpdateUI(() => StatusMessage = $"保存状态失败: {ex.Message}");
                }

                if (newEnabled)
                {
                    // 启用：开始连接（需要在 UI 线程创建，因为涉及字典操作）
                    UpdateUI(() => StartPlcCommunication(plc));
                }
                else
                {
                    // 禁用：异步停止连接
                    await StopPlcCommunicationAsync(stationName);
                }
            });
        }

        private void StartPlcCommunication(PlcConnectionItem plcItem)
        {
            IPlcClient client;

            switch (plcItem.Protocol)
            {
                case ProtocolType.S7:
                    var s7Config = plcItem.ToS7Config();
                    client = new S7Client(s7Config);
                    break;
                case ProtocolType.ModbusTcp:
                    var modbusConfig = plcItem.ToModbusConfig();
                    client = new ModbusTcpClient(modbusConfig);
                    break;
                case ProtocolType.OpcUa:
                    var opcUaConfig = plcItem.ToOpcUaConfig();
                    client = new OpcUaClient(opcUaConfig);
                    break;
                default:
                    throw new NotSupportedException($"不支持的协议类型: {plcItem.Protocol}");
            }

            _plcClients[plcItem.StationName] = client;

            var cts = new CancellationTokenSource();
            _cancellationTokenSources[plcItem.StationName] = cts;

            var thread = new Thread(() => PlcCommunicationThread(plcItem, client, cts.Token))
            {
                IsBackground = true,
                Name = $"PLC-{plcItem.StationName}"
            };
            _plcThreads[plcItem.StationName] = thread;
            thread.Start();
        }

        private async void PlcCommunicationThread(PlcConnectionItem plcItem, IPlcClient client, CancellationToken cancellationToken)
        {
            const int reconnectInterval = 5000;
            const int heartbeatInterval = 1000;

            try
            {
                bool connected = await client.ConnectAsync();
                UpdateUI(() =>
                {
                    plcItem.IsConnected = connected;
                    StatusMessage = connected ? $"已连接: {plcItem.StationName}" : $"连接失败: {plcItem.StationName}";
                });

                // 如果是 OPC UA 订阅模式，初始化订阅
                if (connected && client is OpcUaClient opcUaClient &&
                    opcUaClient.Config.CollectionMode == OpcUaCollectionMode.Subscription)
                {
                    await InitializeOpcUaSubscriptionAsync(plcItem, opcUaClient);
                }

                while (!cancellationToken.IsCancellationRequested)
                {
                    bool isConnected = client.IsConnected;
                    if (isConnected)
                    {
                        bool reallyConnected = await client.CheckConnectionAsync();
                        if (!reallyConnected)
                        {
                            isConnected = false;
                        }
                    }

                    if (!isConnected)
                    {
                        UpdateUI(() =>
                        {
                            plcItem.IsConnected = false;
                            plcItem.ConnectionStatus = "正在重连...";
                        });

                        connected = await client.ConnectAsync();
                        UpdateUI(() => plcItem.IsConnected = connected);

                        if (!connected)
                        {
                            await Task.Delay(reconnectInterval, cancellationToken);
                            continue;
                        }
                    }

                    await Task.Delay(heartbeatInterval, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
                // 正常取消
            }
            finally
            {
                await client.DisconnectAsync();
                UpdateUI(() => plcItem.IsConnected = false);
            }
        }

        private void StopPlcCommunication(string stationName)
        {
            StopPlcCommunicationAsync(stationName).Wait();
        }

        private async Task StopPlcCommunicationAsync(string stationName)
        {
            if (_cancellationTokenSources.TryGetValue(stationName, out var cts))
            {
                cts.Cancel();
                _cancellationTokenSources.Remove(stationName);
            }

            // 清理订阅管理器
            if (_subscriptionManagers.TryGetValue(stationName, out var subscriptionManager))
            {
                try
                {
                    using var timeoutCts = new CancellationTokenSource(3000);
                    await subscriptionManager.StopAsync().WaitAsync(timeoutCts.Token);
                    subscriptionManager.Dispose();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"停止订阅管理器异常: {ex.Message}");
                }
                _subscriptionManagers.Remove(stationName);
            }

            if (_plcClients.TryGetValue(stationName, out var client))
            {
                client.Dispose();
                _plcClients.Remove(stationName);
            }

            _plcThreads.Remove(stationName);
        }

        /// <summary>
        /// 初始化 OPC UA 订阅
        /// </summary>
        private async Task InitializeOpcUaSubscriptionAsync(PlcConnectionItem plcItem, OpcUaClient opcUaClient)
        {
            try
            {
                // 获取项目名称
                if (!_stationProjectMap.TryGetValue(plcItem.StationName, out var projectName))
                {
                    projectName = "未知项目";
                }

                // 获取该站点的变量列表
                var variables = _dbContext.GetVariablesByStationName(plcItem.StationName);
                if (variables.Count == 0)
                {
                    System.Diagnostics.Debug.WriteLine($"OPC UA 订阅: {plcItem.StationName} 没有配置变量");
                    return;
                }

                // 创建订阅管理器
                var subscriptionManager = new OpcUaSubscriptionManager(
                    opcUaClient,
                    plcItem.StationName,
                    projectName);

                // 订阅数据变化事件（用于转发）
                subscriptionManager.VariableDataChanged += OnSubscriptionVariableDataChanged;

                // 订阅 UI 更新事件
                subscriptionManager.UiUpdateRequested += OnSubscriptionUiUpdateRequested;

                // 初始化订阅
                var config = new OpcUaSubscriptionConfig
                {
                    PublishingInterval = plcItem.SubscriptionPublishingInterval,
                    SamplingInterval = plcItem.SubscriptionSamplingInterval,
                    DeadbandValue = plcItem.SubscriptionDeadbandValue
                };
                await subscriptionManager.InitializeAsync(variables, config);

                // 保存管理器引用
                _subscriptionManagers[plcItem.StationName] = subscriptionManager;

                UpdateUI(() => StatusMessage = $"OPC UA 订阅已启动: {plcItem.StationName}, 变量数: {variables.Count}");
                System.Diagnostics.Debug.WriteLine($"OPC UA 订阅初始化完成: {plcItem.StationName}, 变量数: {variables.Count}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"OPC UA 订阅初始化失败: {ex.Message}");
                UpdateUI(() => StatusMessage = $"订阅初始化失败: {plcItem.StationName} - {ex.Message}");
            }
        }

        /// <summary>
        /// 订阅数据变化事件处理（推送到转发服务）
        /// </summary>
        private void OnSubscriptionVariableDataChanged(object? sender, List<VariableData> variableDataList)
        {
            if (variableDataList.Count == 0) return;

            try
            {
                // 推送到 TCP 转发服务
                _forwardService.PushData(variableDataList);

                // 推送到 WebSocket 转发服务
                _wsForwardService.PushData(variableDataList);

                // 推送到 MQTT 转发服务
                if (_mqttForwardService.IsConnected)
                {
                    _mqttForwardService.PushData(variableDataList);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"订阅数据转发异常: {ex.Message}");
            }
        }

        /// <summary>
        /// 订阅 UI 更新事件处理
        /// </summary>
        private void OnSubscriptionUiUpdateRequested(object? sender, List<(int Id, object? Value)> updates)
        {
            if (updates.Count == 0) return;

            UpdateUI(() =>
            {
                foreach (var (id, value) in updates)
                {
                    if (_variableIndex.TryGetValue(id, out var uiVariable))
                    {
                        uiVariable.CurrentValue = value;
                    }
                }
            });
        }

        private void UpdateUI(Action action)
        {
            if (Application.Current?.Dispatcher != null)
            {
                try
                {
                    // 检查应用程序是否正在关闭
                    if (!Application.Current.Dispatcher.HasShutdownStarted)
                    {
                        Application.Current.Dispatcher.BeginInvoke(action);
                    }
                }
                catch (TaskCanceledException)
                {
                    // 程序正在关闭，忽略UI更新异常
                }
                catch (InvalidOperationException)
                {
                    // 程序正在关闭，忽略UI更新异常
                }
            }
            else
            {
                try
                {
                    action();
                }
                catch
                {
                    // 忽略异常，通常发生在程序关闭时
                }
            }
        }

        #endregion

        #region OPC UA Node Browser

        private bool CanExecuteBrowseOpcUaNodes() =>
            SelectedPlc != null &&
            SelectedPlc.Protocol == ProtocolType.OpcUa &&
            SelectedPlc.IsConnected &&
            _plcClients.ContainsKey(SelectedPlc.StationName);

        private void ExecuteBrowseOpcUaNodes()
        {
            if (SelectedPlc == null) return;

            if (!_plcClients.TryGetValue(SelectedPlc.StationName, out var client))
            {
                MessageBox.Show("OPC UA 客户端未连接", "错误", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (client is not OpcUaClient opcUaClient)
            {
                MessageBox.Show("当前连接不是 OPC UA 协议", "错误", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                var browserWindow = new OpcUaNodeBrowserWindow(opcUaClient)
                {
                    Owner = Application.Current.MainWindow
                };

                if (browserWindow.ShowDialog() == true && browserWindow.ImportedVariables != null)
                {
                    // 导入选中的变量
                    int importedCount = 0;
                    int skippedCount = 0;
                    var existingNames = Variables.Select(v => v.VariableName).ToHashSet(StringComparer.OrdinalIgnoreCase);

                    foreach (var importedVar in browserWindow.ImportedVariables)
                    {
                        // 检查重复
                        if (existingNames.Contains(importedVar.VariableName))
                        {
                            skippedCount++;
                            continue;
                        }

                        // 解析数据类型
                        if (!Enum.TryParse<PlcDataType>(importedVar.DataType, true, out var dataType))
                        {
                            dataType = PlcDataType.Real; // 默认类型
                        }

                        var variable = new Variable
                        {
                            VariableName = importedVar.VariableName,
                            VariableAddress = importedVar.NodeId, // OPC UA 使用 NodeId 作为地址
                            VariableType = dataType,
                            Remark = $"从 OPC UA 导入",
                            PlcStationName = SelectedPlc.StationName
                        };

                        int id = _dbContext.AddVariable(variable);
                        variable.Id = id;
                        Variables.Add(variable);
                        existingNames.Add(importedVar.VariableName);
                        importedCount++;
                    }

                    if (skippedCount > 0)
                    {
                        StatusMessage = $"成功导入 {importedCount} 个变量，跳过 {skippedCount} 个同名变量";
                    }
                    else
                    {
                        StatusMessage = $"成功导入 {importedCount} 个变量";
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"浏览节点失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        #endregion

        #region Variable Operations

        private void LoadVariablesForPlc()
        {
            Variables.Clear();
            if (SelectedPlc != null)
            {
                try
                {
                    var variables = _dbContext.GetVariablesByStationName(SelectedPlc.StationName);
                    foreach (var variable in variables)
                    {
                        Variables.Add(variable);
                    }
                }
                catch (Exception ex)
                {
                    StatusMessage = $"加载变量失败: {ex.Message}";
                }
            }
        }

        private bool CanExecuteAddVariable() => SelectedPlc != null && !string.IsNullOrWhiteSpace(VariableName) && !string.IsNullOrWhiteSpace(VariableAddress);

        private void ExecuteAddVariable()
        {
            if (SelectedPlc == null) return;

            try
            {
                var variable = new Variable
                {
                    VariableName = VariableName,
                    VariableAddress = VariableAddress,
                    VariableType = VariableType,
                    Remark = VariableRemark,
                    PlcStationName = SelectedPlc.StationName
                };

                int id = _dbContext.AddVariable(variable);
                variable.Id = id;

                Variables.Add(variable);
                SelectedVariable = variable;
                StatusMessage = $"已添加变量: {VariableName}";

                // 清空输入
                VariableName = string.Empty;
                VariableAddress = string.Empty;
                VariableRemark = string.Empty;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"添加变量失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private bool CanExecuteDeleteVariable() => SelectedVariable != null;

        private void ExecuteDeleteVariable()
        {
            if (SelectedVariable == null) return;

            try
            {
                _dbContext.DeleteVariable(SelectedVariable.Id);
                var name = SelectedVariable.VariableName;
                Variables.Remove(SelectedVariable);
                SelectedVariable = null;
                StatusMessage = $"已删除变量: {name}";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"删除变量失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private bool CanExecuteReadVariable() => SelectedVariable != null && SelectedPlc?.IsConnected == true;

        private async void ExecuteReadVariable()
        {
            if (SelectedVariable == null || SelectedPlc == null) return;

            if (!_plcClients.TryGetValue(SelectedPlc.StationName, out var client))
            {
                SelectedVariable.LastError = "PLC未连接";
                StatusMessage = "PLC未连接，无法读取变量";
                return;
            }

            try
            {
                object? value = SelectedVariable.VariableType switch
                {
                    PlcDataType.Bit => await client.ReadBoolAsync(SelectedVariable.VariableAddress),
                    PlcDataType.Byte => await client.ReadByteAsync(SelectedVariable.VariableAddress),
                    PlcDataType.Word => await client.ReadWordAsync(SelectedVariable.VariableAddress),
                    PlcDataType.DWord => await client.ReadDWordAsync(SelectedVariable.VariableAddress),
                    PlcDataType.Int => await client.ReadIntAsync(SelectedVariable.VariableAddress),
                    PlcDataType.DInt => await client.ReadDIntAsync(SelectedVariable.VariableAddress),
                    PlcDataType.Real => await client.ReadRealAsync(SelectedVariable.VariableAddress),
                    _ => null
                };

                SelectedVariable.CurrentValue = value;
                SelectedVariable.LastError = null;
                StatusMessage = $"读取成功: {SelectedVariable.VariableName} = {value}";
            }
            catch (Exception ex)
            {
                string errorMsg = ex.Message;
                if (errorMsg.Contains("81-04"))
                {
                    errorMsg = "访问被拒绝 (81-04) - 请在TIA Portal中启用PUT/GET访问";
                }
                else if (errorMsg.Contains("Received") && errorMsg.Contains("bytes"))
                {
                    errorMsg = "通讯错误 - 请检查PLC设置";
                }
                else if (errorMsg.Length > 80)
                {
                    errorMsg = errorMsg.Substring(0, 80) + "...";
                }
                SelectedVariable.LastError = errorMsg;
                SelectedVariable.CurrentValue = null;
                StatusMessage = $"读取失败: {errorMsg}";
            }
        }

        private bool CanExecuteReadAllVariables() => SelectedPlc?.IsConnected == true && Variables.Count > 0;

        private async void ExecuteReadAllVariables()
        {
            if (SelectedPlc == null || Variables.Count == 0) return;

            if (!_plcClients.TryGetValue(SelectedPlc.StationName, out var client))
            {
                StatusMessage = "PLC未连接，无法读取变量";
                return;
            }

            int successCount = 0;
            int failCount = 0;
            StatusMessage = "正在读取所有变量...";

            try
            {
                // 使用 ToList() 创建副本，避免集合修改异常
                var variableList = Variables.ToList();

                foreach (var variable in variableList)
                {
                    try
                    {
                        object? value = variable.VariableType switch
                        {
                            PlcDataType.Bit => await client.ReadBoolAsync(variable.VariableAddress),
                            PlcDataType.Byte => await client.ReadByteAsync(variable.VariableAddress),
                            PlcDataType.Word => await client.ReadWordAsync(variable.VariableAddress),
                            PlcDataType.DWord => await client.ReadDWordAsync(variable.VariableAddress),
                            PlcDataType.Int => await client.ReadIntAsync(variable.VariableAddress),
                            PlcDataType.DInt => await client.ReadDIntAsync(variable.VariableAddress),
                            PlcDataType.Real => await client.ReadRealAsync(variable.VariableAddress),
                            _ => null
                        };

                        variable.CurrentValue = value;
                        variable.LastError = null; // 清除之前的错误
                        successCount++;
                    }
                    catch (Exception ex)
                    {
                        // 提取简短的错误信息
                        string errorMsg = ex.Message;
                        if (errorMsg.Contains("81-04"))
                        {
                            errorMsg = "访问被拒绝 (81-04)";
                        }
                        else if (errorMsg.Contains("Received") && errorMsg.Contains("bytes"))
                        {
                            errorMsg = "通讯错误 - 请检查PLC设置";
                        }
                        else if (errorMsg.Length > 50)
                        {
                            errorMsg = errorMsg.Substring(0, 50) + "...";
                        }
                        variable.LastError = errorMsg;
                        variable.CurrentValue = null;
                        failCount++;
                    }
                }

                if (failCount > 0)
                {
                    StatusMessage = $"读取完成: 成功 {successCount} 个，失败 {failCount} 个（查看当前值列获取详情）";
                }
                else
                {
                    StatusMessage = $"读取完成: 成功读取 {successCount} 个变量";
                }
            }
            catch (Exception ex)
            {
                // 捕获所有未预期的异常，避免程序崩溃
                StatusMessage = $"读取过程发生错误: {ex.Message}";
            }
        }

        private bool CanExecuteWriteVariable() => SelectedVariable != null && SelectedPlc?.IsConnected == true;

        private async void ExecuteWriteVariable()
        {
            if (SelectedVariable == null || SelectedPlc == null) return;

            if (!_plcClients.TryGetValue(SelectedPlc.StationName, out var client))
            {
                MessageBox.Show("PLC未连接", "错误", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                var value = SelectedVariable.CurrentValue;
                if (value == null)
                {
                    MessageBox.Show("请先设置要写入的值", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                switch (SelectedVariable.VariableType)
                {
                    case PlcDataType.Bit:
                        await client.WriteBoolAsync(SelectedVariable.VariableAddress, Convert.ToBoolean(value));
                        break;
                    case PlcDataType.Byte:
                        await client.WriteByteAsync(SelectedVariable.VariableAddress, Convert.ToByte(value));
                        break;
                    case PlcDataType.Word:
                        await client.WriteWordAsync(SelectedVariable.VariableAddress, Convert.ToUInt16(value));
                        break;
                    case PlcDataType.DWord:
                        await client.WriteDWordAsync(SelectedVariable.VariableAddress, Convert.ToUInt32(value));
                        break;
                    case PlcDataType.Int:
                        await client.WriteIntAsync(SelectedVariable.VariableAddress, Convert.ToInt16(value));
                        break;
                    case PlcDataType.DInt:
                        await client.WriteDIntAsync(SelectedVariable.VariableAddress, Convert.ToInt32(value));
                        break;
                    case PlcDataType.Real:
                        await client.WriteRealAsync(SelectedVariable.VariableAddress, Convert.ToSingle(value));
                        break;
                }

                StatusMessage = $"写入成功: {SelectedVariable.VariableName} = {value}";
            }
            catch (Exception ex)
            {
                StatusMessage = $"写入失败: {ex.Message}";
            }
        }

        private bool CanExecuteWriteAllVariables() => Variables.Count > 0 && SelectedPlc?.IsConnected == true;

        private async void ExecuteWriteAllVariables()
        {
            if (SelectedPlc == null) return;

            if (!_plcClients.TryGetValue(SelectedPlc.StationName, out var client))
            {
                MessageBox.Show("PLC未连接", "错误", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // 过滤出有非空值的变量
            var variablesToWrite = Variables.Where(v => !string.IsNullOrWhiteSpace(v.CurrentValue?.ToString())).ToList();

            if (variablesToWrite.Count == 0)
            {
                MessageBox.Show("没有需要写入的变量（所有变量值均为空）", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            int successCount = 0;
            int failCount = 0;
            var errors = new List<string>();

            foreach (var variable in variablesToWrite)
            {
                try
                {
                    var value = variable.CurrentValue;

                    switch (variable.VariableType)
                    {
                        case PlcDataType.Bit:
                            await client.WriteBoolAsync(variable.VariableAddress, Convert.ToBoolean(value));
                            break;
                        case PlcDataType.Byte:
                            await client.WriteByteAsync(variable.VariableAddress, Convert.ToByte(value));
                            break;
                        case PlcDataType.Word:
                            await client.WriteWordAsync(variable.VariableAddress, Convert.ToUInt16(value));
                            break;
                        case PlcDataType.DWord:
                            await client.WriteDWordAsync(variable.VariableAddress, Convert.ToUInt32(value));
                            break;
                        case PlcDataType.Int:
                            await client.WriteIntAsync(variable.VariableAddress, Convert.ToInt16(value));
                            break;
                        case PlcDataType.DInt:
                            await client.WriteDIntAsync(variable.VariableAddress, Convert.ToInt32(value));
                            break;
                        case PlcDataType.Real:
                            await client.WriteRealAsync(variable.VariableAddress, Convert.ToSingle(value));
                            break;
                    }

                    successCount++;
                }
                catch (Exception ex)
                {
                    failCount++;
                    errors.Add($"{variable.VariableName}: {ex.Message}");
                }
            }

            if (failCount > 0)
            {
                StatusMessage = $"写入完成: 成功 {successCount} 个, 失败 {failCount} 个";
                MessageBox.Show($"写入完成\n成功: {successCount} 个\n失败: {failCount} 个\n\n失败详情:\n{string.Join("\n", errors.Take(5))}",
                    "写入结果", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                StatusMessage = $"全部写入成功: {successCount} 个变量";
            }
        }

        /// <summary>
        /// 处理远程写入请求（来自 TCP/WebSocket 客户端）
        /// </summary>
        private async void OnWriteRequested(object? sender, WriteRequestEventArgs e)
        {
            try
            {
                var request = e.Request;

                // 查找对应的 PLC 客户端
                if (!_plcClients.TryGetValue(request.StationName, out var client))
                {
                    e.ResultSource.SetResult((false, $"PLC站点 '{request.StationName}' 未连接"));
                    return;
                }

                if (!client.IsConnected)
                {
                    e.ResultSource.SetResult((false, $"PLC站点 '{request.StationName}' 已断开连接"));
                    return;
                }

                // 解析数据类型
                if (!Enum.TryParse<PlcDataType>(request.DataType, true, out var dataType))
                {
                    e.ResultSource.SetResult((false, $"不支持的数据类型: {request.DataType}"));
                    return;
                }

                // 执行写入操作
                var value = request.Value;
                switch (dataType)
                {
                    case PlcDataType.Bit:
                        await client.WriteBoolAsync(request.Address, Convert.ToBoolean(value));
                        break;
                    case PlcDataType.Byte:
                        await client.WriteByteAsync(request.Address, Convert.ToByte(value));
                        break;
                    case PlcDataType.Word:
                        await client.WriteWordAsync(request.Address, Convert.ToUInt16(value));
                        break;
                    case PlcDataType.DWord:
                        await client.WriteDWordAsync(request.Address, Convert.ToUInt32(value));
                        break;
                    case PlcDataType.Int:
                        await client.WriteIntAsync(request.Address, Convert.ToInt16(value));
                        break;
                    case PlcDataType.DInt:
                        await client.WriteDIntAsync(request.Address, Convert.ToInt32(value));
                        break;
                    case PlcDataType.Real:
                        await client.WriteRealAsync(request.Address, Convert.ToSingle(value));
                        break;
                    default:
                        e.ResultSource.SetResult((false, $"不支持写入的数据类型: {dataType}"));
                        return;
                }

                UpdateUI(() => StatusMessage = $"远程写入成功: {request.StationName}/{request.Address} = {value}");
                e.ResultSource.SetResult((true, "写入成功"));
            }
            catch (Exception ex)
            {
                e.ResultSource.SetResult((false, $"写入失败: {ex.Message}"));
            }
        }

        private bool CanExecuteImportVariables() => SelectedPlc != null;

        private void ExecuteImportVariables()
        {
            if (SelectedPlc == null) return;

            var openFileDialog = new OpenFileDialog
            {
                Filter = "Excel文件 (*.xlsx)|*.xlsx|所有文件 (*.*)|*.*",
                Title = "选择要导入的Excel文件"
            };

            if (openFileDialog.ShowDialog() != true) return;

            try
            {
                using var package = new ExcelPackage(new FileInfo(openFileDialog.FileName));
                var worksheet = package.Workbook.Worksheets.FirstOrDefault();
                if (worksheet == null)
                {
                    MessageBox.Show("Excel文件中没有工作表", "错误", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                int rowCount = worksheet.Dimension?.Rows ?? 0;
                if (rowCount < 2)
                {
                    MessageBox.Show("Excel文件中没有数据", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                int importedCount = 0;
                int skippedCount = 0;
                // 获取现有变量名列表用于检查重复
                var existingNames = Variables.Select(v => v.VariableName).ToHashSet(StringComparer.OrdinalIgnoreCase);

                for (int row = 2; row <= rowCount; row++) // 从第2行开始，第1行是表头
                {
                    var variableName = worksheet.Cells[row, 1].Value?.ToString()?.Trim();
                    var variableAddress = worksheet.Cells[row, 2].Value?.ToString()?.Trim();
                    var variableTypeStr = worksheet.Cells[row, 3].Value?.ToString()?.Trim();
                    var remark = worksheet.Cells[row, 4].Value?.ToString()?.Trim();

                    if (string.IsNullOrEmpty(variableName) || string.IsNullOrEmpty(variableAddress))
                        continue;

                    // 检查是否存在同名变量，如果存在则跳过
                    if (existingNames.Contains(variableName))
                    {
                        skippedCount++;
                        continue;
                    }

                    // 解析变量类型
                    PlcDataType variableType = PlcDataType.Bit;
                    if (!string.IsNullOrEmpty(variableTypeStr) && Enum.TryParse<PlcDataType>(variableTypeStr, true, out var parsedType))
                    {
                        variableType = parsedType;
                    }

                    var variable = new Variable
                    {
                        VariableName = variableName,
                        VariableAddress = variableAddress,
                        VariableType = variableType,
                        Remark = remark ?? string.Empty,
                        PlcStationName = SelectedPlc.StationName
                    };

                    int id = _dbContext.AddVariable(variable);
                    variable.Id = id;
                    Variables.Add(variable);
                    existingNames.Add(variableName); // 添加到已存在列表，防止Excel中有重复
                    importedCount++;
                }

                if (skippedCount > 0)
                {
                    StatusMessage = $"成功导入 {importedCount} 个变量，跳过 {skippedCount} 个同名变量";
                }
                else
                {
                    StatusMessage = $"成功导入 {importedCount} 个变量";
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"导入失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private bool CanExecuteExportVariables() => SelectedPlc != null && Variables.Count > 0;

        private void ExecuteExportVariables()
        {
            if (SelectedPlc == null || Variables.Count == 0) return;

            var saveFileDialog = new SaveFileDialog
            {
                Filter = "Excel文件 (*.xlsx)|*.xlsx",
                Title = "保存变量到Excel",
                FileName = $"{SelectedPlc.StationName}_变量表.xlsx"
            };

            if (saveFileDialog.ShowDialog() != true) return;

            try
            {
                using var package = new ExcelPackage();
                var worksheet = package.Workbook.Worksheets.Add("变量列表");

                // 写入表头
                worksheet.Cells[1, 1].Value = "变量名";
                worksheet.Cells[1, 2].Value = "地址";
                worksheet.Cells[1, 3].Value = "类型";
                worksheet.Cells[1, 4].Value = "备注";

                // 设置表头样式
                using (var range = worksheet.Cells[1, 1, 1, 4])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                }

                // 写入数据
                int row = 2;
                foreach (var variable in Variables)
                {
                    worksheet.Cells[row, 1].Value = variable.VariableName;
                    worksheet.Cells[row, 2].Value = variable.VariableAddress;
                    worksheet.Cells[row, 3].Value = variable.VariableType.ToString();
                    worksheet.Cells[row, 4].Value = variable.Remark;
                    row++;
                }

                // 自动调整列宽
                worksheet.Cells.AutoFitColumns();

                // 保存文件
                package.SaveAs(new FileInfo(saveFileDialog.FileName));
                StatusMessage = $"成功导出 {Variables.Count} 个变量到 {saveFileDialog.FileName}";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"导出失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        #endregion

        #region Forward Service Operations

        private bool CanExecuteStartForwardService() => !IsForwardServiceRunning;

        private void ExecuteStartForwardService()
        {
            try
            {
                _forwardService.Start(ForwardPort);
                IsForwardServiceRunning = true;

                // 启动数据采集和转发任务
                _forwardCts = new CancellationTokenSource();
                _forwardTask = Task.Run(() => ForwardDataLoopAsync(_forwardCts.Token));
            }
            catch (Exception ex)
            {
                MessageBox.Show($"启动转发服务失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private bool CanExecuteStopForwardService() => IsForwardServiceRunning;

        private void ExecuteStopForwardService()
        {
            try
            {
                _forwardCts?.Cancel();
                _forwardService.Stop();
                IsForwardServiceRunning = false;
                ForwardClientCount = 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"停止转发服务失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // WebSocket 转发服务
        private bool CanExecuteStartWsForwardService() => !IsWsForwardServiceRunning;

        private void ExecuteStartWsForwardService()
        {
            try
            {
                _wsForwardService.Start(WsForwardPort);
                IsWsForwardServiceRunning = true;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"启动 WebSocket 服务失败: {ex.Message}\n\n提示: 可能需要以管理员身份运行程序，或使用 netsh 命令添加 URL 保留。", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private bool CanExecuteStopWsForwardService() => IsWsForwardServiceRunning;

        private void ExecuteStopWsForwardService()
        {
            try
            {
                _wsForwardService.Stop();
                IsWsForwardServiceRunning = false;
                WsForwardClientCount = 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"停止 WebSocket 服务失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // MQTT 转发服务
        private bool CanExecuteStartMqttService() => !IsMqttServiceRunning;

        private async void ExecuteStartMqttService()
        {
            try
            {
                var config = new MqttConnectionConfig
                {
                    BrokerAddress = MqttBrokerAddress,
                    BrokerPort = MqttBrokerPort,
                    UseAuthentication = MqttUseAuthentication,
                    Username = MqttUsername,
                    Password = MqttPassword,
                    UseTls = MqttUseTls,
                    AllowUntrustedCertificates = MqttAllowUntrustedCertificates
                };

                await _mqttForwardService.StartAsync(config);
                IsMqttServiceRunning = true;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"启动 MQTT 服务失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private bool CanExecuteStopMqttService() => IsMqttServiceRunning;

        private async void ExecuteStopMqttService()
        {
            try
            {
                await _mqttForwardService.StopAsync();
                IsMqttServiceRunning = false;
                IsMqttConnected = false;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"停止 MQTT 服务失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// 刷新变量缓存（如果过期）
        /// </summary>
        private void RefreshVariableCacheIfNeeded()
        {
            if (DateTime.Now < _cacheExpiry)
                return;

            lock (_cacheLock)
            {
                if (DateTime.Now < _cacheExpiry)
                    return;

                _variableCache.Clear();
                _stationProjectMap.Clear();

                // 获取所有启用转发的项目
                var forwardEnabledProjects = Projects
                    .Where(p => p.IsForwardEnabled)
                    .ToDictionary(p => p.Id, p => p.ProjectName);

                // 遍历所有PLC连接，构建缓存
                foreach (var kvp in _plcClients)
                {
                    var stationName = kvp.Key;
                    var plcConnection = _dbContext.GetPlcConnectionByStationName(stationName);
                    if (plcConnection == null)
                        continue;

                    // 检查该项目是否启用了转发
                    if (!forwardEnabledProjects.TryGetValue(plcConnection.ProjectId, out var projectName))
                        continue;

                    _stationProjectMap[stationName] = projectName;
                    _variableCache[stationName] = _dbContext.GetVariablesByStationName(stationName);
                }

                _cacheExpiry = DateTime.Now.AddSeconds(CacheRefreshSeconds);
            }
        }

        /// <summary>
        /// 构建变量索引（用于快速UI更新）
        /// </summary>
        private void BuildVariableIndex()
        {
            _variableIndex = Variables.ToDictionary(v => v.Id);
        }

        /// <summary>
        /// 使缓存失效（配置变更时调用）
        /// </summary>
        public void InvalidateVariableCache()
        {
            lock (_cacheLock)
            {
                _cacheExpiry = DateTime.MinValue;
            }
        }

        /// <summary>
        /// 数据采集和转发循环（高性能批量读取版本）
        /// </summary>
        private async Task ForwardDataLoopAsync(CancellationToken cancellationToken)
        {
            // 构建变量索引
            UpdateUI(() => BuildVariableIndex());

            while (!cancellationToken.IsCancellationRequested)
            {
                var stopwatch = System.Diagnostics.Stopwatch.StartNew();

                try
                {
                    // 刷新变量缓存（如果过期）
                    RefreshVariableCacheIfNeeded();

                    // 并行采集所有已连接PLC的变量数据（排除使用订阅模式的 OPC UA 客户端）
                    var tasks = _plcClients
                        .Where(kvp => kvp.Value.IsConnected && _variableCache.ContainsKey(kvp.Key))
                        .Where(kvp =>
                        {
                            // 如果是 OPC UA 客户端且使用订阅模式，则排除（由订阅管理器处理）
                            if (kvp.Value is OpcUaClient opcUaClient &&
                                opcUaClient.Config.CollectionMode == OpcUaCollectionMode.Subscription)
                            {
                                return false;
                            }
                            return true;
                        })
                        .Select(async kvp =>
                        {
                            var stationName = kvp.Key;
                            var client = kvp.Value;

                            try
                            {
                                var variables = _variableCache[stationName];
                                if (variables.Count == 0)
                                    return (stationName, new Dictionary<string, object?>(), variables);

                                // 构建批量读取请求
                                var requests = variables.Select(v => new VariableReadRequest(v.VariableAddress, v.VariableType));

                                // 使用批量读取，设置超时（采集周期的80%）
                                var timeoutMs = Math.Max(500, (int)(ForwardInterval * 0.8));
                                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                                cts.CancelAfter(timeoutMs);

                                try
                                {
                                    var values = await client.ReadBatchAsync(requests);
                                    return (stationName, values, variables);
                                }
                                catch (OperationCanceledException)
                                {
                                    System.Diagnostics.Debug.WriteLine($"PLC {stationName} 批量读取超时");
                                    return (stationName, new Dictionary<string, object?>(), variables);
                                }
                            }
                            catch (Exception ex)
                            {
                                System.Diagnostics.Debug.WriteLine($"PLC {stationName} 采集异常: {ex.Message}");
                                return (stationName, new Dictionary<string, object?>(), new List<Variable>());
                            }
                        })
                        .ToList();

                    // 等待所有PLC采集完成
                    var results = await Task.WhenAll(tasks);

                    // 收集所有变量数据和UI更新
                    var allVariableData = new List<VariableData>();
                    var uiUpdates = new List<(int Id, object? Value)>();

                    foreach (var (stationName, values, variables) in results)
                    {
                        if (!_stationProjectMap.TryGetValue(stationName, out var projectName))
                            continue;

                        foreach (var variable in variables)
                        {
                            values.TryGetValue(variable.VariableAddress, out var value);

                            uiUpdates.Add((variable.Id, value));

                            allVariableData.Add(new VariableData
                            {
                                Name = variable.VariableName,
                                Address = variable.VariableAddress,
                                DataType = variable.VariableType.ToString(),
                                Value = value,
                                StationName = stationName,
                                ProjectName = projectName,
                                Remark = variable.Remark ?? string.Empty
                            });
                        }
                    }

                    // 批量更新UI（单次Dispatcher调用）
                    if (uiUpdates.Count > 0)
                    {
                        UpdateUI(() =>
                        {
                            foreach (var (id, value) in uiUpdates)
                            {
                                if (_variableIndex.TryGetValue(id, out var uiVariable))
                                {
                                    uiVariable.CurrentValue = value;
                                }
                            }
                        });
                    }

                    // 推送数据到转发服务
                    if (allVariableData.Count > 0)
                    {
                        _forwardService.PushData(allVariableData);
                        _wsForwardService.PushData(allVariableData);

                        // 推送到 MQTT 服务
                        if (_mqttForwardService.IsConnected)
                        {
                            _mqttForwardService.PushData(allVariableData);
                        }
                    }

                    // 记录采集耗时
                    stopwatch.Stop();
                    System.Diagnostics.Debug.WriteLine($"采集完成: {allVariableData.Count} 个变量, 耗时 {stopwatch.ElapsedMilliseconds}ms");

                    // 等待下一周期（扣除已用时间）
                    var elapsed = (int)stopwatch.ElapsedMilliseconds;
                    var delay = Math.Max(0, ForwardInterval - elapsed);
                    if (delay > 0)
                        await Task.Delay(delay, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"采集循环异常: {ex.Message}");
                    // 继续循环
                    await Task.Delay(1000, cancellationToken);
                }
            }
        }

        #endregion

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        /// <summary>
        /// 清理资源
        /// </summary>
        public void Cleanup()
        {
            // 停止转发服务
            _forwardCts?.Cancel();
            _forwardService.Stop();
            _forwardService.Dispose();

            // 停止 MQTT 服务
            try
            {
                _mqttForwardService.StopAsync().GetAwaiter().GetResult();
                _mqttForwardService.Dispose();
            }
            catch { }

            foreach (var cts in _cancellationTokenSources.Values)
            {
                cts.Cancel();
            }

            foreach (var client in _plcClients.Values)
            {
                client.Dispose();
            }

            _cancellationTokenSources.Clear();
            _plcClients.Clear();
            _plcThreads.Clear();

            // 停止 WinCC 客户端连接
            foreach (var client in _winccClients.Values)
            {
                try { client.Dispose(); } catch { }
            }
            _winccClients.Clear();
        }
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

        public event EventHandler? CanExecuteChanged
        {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }

        public bool CanExecute(object? parameter) => _canExecute?.Invoke() ?? true;

        public void Execute(object? parameter) => _execute();
    }
}
