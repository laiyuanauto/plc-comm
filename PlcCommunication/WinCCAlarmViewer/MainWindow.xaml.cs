using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MessageBox = System.Windows.MessageBox;
using Brushes = System.Windows.Media.Brushes;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;

namespace WinCCAlarmViewer
{
    public partial class MainWindow : Window
    {
        private readonly WinCCAlarmService _service = new();
        private readonly SqlServerSyncService _syncService = new();
        private readonly DispatcherTimer _syncTimer = new();
        private readonly SettingsStore _settings = new();

        private List<AlarmRecord> _currentRecords = new();
        private bool _isSyncing;
        private WinccCollectionService? _forwarderService;

        public MainWindow()
        {
            InitializeComponent();
            try
            {
                var iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "favicon.ico");
                if (File.Exists(iconPath))
                    Icon = BitmapFrame.Create(new Uri(iconPath, UriKind.Absolute));
            }
            catch { }
            _syncTimer.Tick += SyncTimer_Tick;
            Loaded += MainWindow_Loaded;
            Closing += MainWindow_Closing;
            LoadAllSettings();
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            await AutoReadDatasourceName();
        }

        private async Task AutoReadDatasourceName()
        {
            TxtStatus.Text = "正在从 WinCC Runtime 读取数据库名称 (@DatasourceNameRT)...";
            BtnRefreshDb.IsEnabled = false;
            try
            {
                string dbName = await WinCCRuntimeHelper.ReadDatasourceNameAsync();
                TxtCatalog.Text = dbName;
                TxtCatalog.IsReadOnly = false;
                TxtCatalog.Background = Brushes.White;
                TxtCatalog.Foreground = Brushes.Black;
                TxtStatus.Text = "已自动获取数据库名称: " + dbName;
            }
            catch (Exception ex)
            {
                TxtCatalog.Text = "";
                TxtCatalog.IsReadOnly = false;
                TxtCatalog.Background = Brushes.White;
                TxtCatalog.Foreground = Brushes.Black;
                TxtStatus.Text = "自动读取数据库名失败: " + ex.Message + "（请手动输入）";
            }
            finally
            {
                BtnRefreshDb.IsEnabled = true;
            }
        }

        private async void BtnRefreshDb_Click(object sender, RoutedEventArgs e)
        {
            await AutoReadDatasourceName();
        }

        private async void BtnQuery_Click(object sender, RoutedEventArgs e)
        {
            _service.Server = TxtServer.Text.Trim();
            _service.Catalog = TxtCatalog.Text.Trim();
            _service.View = TxtView.Text.Trim();

            BtnQuery.IsEnabled = false;
            BtnQuery.Content = "查询中...";
            TxtStatus.Text = "正在连接 " + _service.Server + " ...";
            TxtRecordCount.Text = "";
            DgAlarms.ItemsSource = null;

            try
            {
                var (records, version) = await _service.QueryAlarmsAsync();
                var operatorMessages = records.Where(r => r.Typename == "操作员消息").ToList();
                _currentRecords = operatorMessages;
                DgAlarms.ItemsSource = operatorMessages;
                TxtRecordCount.Text = $"共 {operatorMessages.Count} 条记录（原始 {records.Count} 条）";

                TxtStatus.Text = records.Count > 0
                    ? "查询成功 | 服务器版本: " + version
                    : "查询成功，但未找到报警记录。";
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "查询失败: " + ex.Message;
                TxtRecordCount.Text = "共 0 条记录";

                var msg = $"错误类型: {ex.GetType().Name}\n错误信息: {ex.Message}\n\n";
                if (ex.InnerException != null)
                    msg += "内部错误: " + ex.InnerException.Message + "\n\n";
                msg += "常见原因:\n  - WinCC Connectivity Pack 未安装或未授权\n  - WinCC Runtime 未启动\n  - 数据库名称（Catalog）拼写错误\n  - 本程序必须以 x86 (32位) 运行";

                MessageBox.Show(msg, "查询失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                BtnQuery.IsEnabled = true;
                BtnQuery.Content = "查询报警";
            }
        }

        private void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            if (_currentRecords.Count == 0)
            {
                MessageBox.Show("没有数据可导出，请先查询。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dlg = new SaveFileDialog
            {
                Filter = "CSV 文件 (*.csv)|*.csv",
                DefaultExt = ".csv",
                FileName = $"WinCC报警记录_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
            };

            if (dlg.ShowDialog() != true) return;

            try
            {
                ExportToCsv(dlg.FileName, _currentRecords);
                TxtStatus.Text = "已导出到: " + dlg.FileName;
                MessageBox.Show($"成功导出 {_currentRecords.Count} 条记录。", "导出成功", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("导出失败: " + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static void ExportToCsv(string filePath, List<AlarmRecord> records)
        {
            var sb = new StringBuilder();
            sb.AppendLine("MsgNr,状态,状态码,时间,毫秒,报警文本,报警类别,报警类型,AlarmTag,优先级,时间差,产生,消失,确认,Class,Type,Counter,Text2,Text3,计算机名,用户名,备注,服务器,AG_NR,CPU_NR,AckType,信息文本");
            foreach (var r in records)
            {
                sb.AppendLine(string.Join(",",
                    r.MsgNr, CsvEscape(r.StateText), r.State,
                    r.DateTime.ToString("yyyy-MM-dd HH:mm:ss"), r.Ms,
                    CsvEscape(r.Text1), CsvEscape(r.Classname), CsvEscape(r.Typename),
                    r.AlarmTag, r.Priority, r.TimeDiff,
                    CsvEscape(r.TxtCame), CsvEscape(r.TxtWent), CsvEscape(r.TxtAck),
                    r.Class, r.Type, r.Counter,
                    CsvEscape(r.Text2), CsvEscape(r.Text3),
                    CsvEscape(r.Computername), CsvEscape(r.Username),
                    CsvEscape(r.Comment), CsvEscape(r.Servername),
                    r.AG_NR, r.CPU_NR, r.AckType, CsvEscape(r.InfoText)));
            }
            File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(true));
        }

        private static string CsvEscape(string? value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            if (value.Contains(',') || value.Contains('"') || value.Contains('\n'))
                return "\"" + value.Replace("\"", "\"\"") + "\"";
            return value;
        }

        #region SQL Server 同步

        private void UpdateSyncServiceParams()
        {
            _syncService.RemoteServer = TxtRemoteServer.Text.Trim();
            _syncService.Database = TxtRemoteDb.Text.Trim();
            _syncService.Username = TxtRemoteUser.Text.Trim();
            _syncService.Password = TxtRemotePassword.Password;
        }

        private async void BtnTestConn_Click(object sender, RoutedEventArgs e)
        {
            UpdateSyncServiceParams();
            BtnTestConn.IsEnabled = false;
            TxtSyncStatus.Text = "正在测试连接...";

            try
            {
                string version = await Task.Run(() => _syncService.TestConnectionAsync());
                TxtSyncStatus.Text = "连接成功 (SQL Server " + version + ")";
                MessageBox.Show("连接远程 SQL Server 成功!\n版本: " + version, "测试成功", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                TxtSyncStatus.Text = "连接失败";
                MessageBox.Show("连接失败: " + ex.Message + "\n\n请检查:\n  - IP 地址是否正确\n  - SQL Server 是否允许远程连接\n  - 防火墙是否开放 1433 端口\n  - 用户名密码是否正确",
                    "连接失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                BtnTestConn.IsEnabled = true;
            }
        }

        private async void BtnStartSync_Click(object sender, RoutedEventArgs e)
        {
            if (!int.TryParse(TxtSyncInterval.Text.Trim(), out int interval) || interval < 5)
            {
                MessageBox.Show("同步间隔最少 5 秒。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            UpdateSyncServiceParams();
            _service.Server = TxtServer.Text.Trim();
            _service.Catalog = TxtCatalog.Text.Trim();
            _service.View = TxtView.Text.Trim();

            TxtSyncStatus.Text = "正在初始化远程数据库...";
            try
            {
                await _syncService.EnsureTableAsync();
            }
            catch (Exception ex)
            {
                TxtSyncStatus.Text = "启动失败";
                MessageBox.Show("无法连接远程数据库: " + ex.Message, "启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            _syncTimer.Interval = TimeSpan.FromSeconds(interval);
            _syncTimer.Start();
            BtnStartSync.IsEnabled = false;
            BtnStopSync.IsEnabled = true;
            SetSyncInputsEnabled(false);
            TxtSyncStatus.Text = $"同步已启动 (每 {interval} 秒)";

            await ExecuteSyncAsync();
        }

        private void BtnStopSync_Click(object sender, RoutedEventArgs e)
        {
            _syncTimer.Stop();
            BtnStartSync.IsEnabled = true;
            BtnStopSync.IsEnabled = false;
            SetSyncInputsEnabled(true);
            TxtSyncStatus.Text = $"同步已停止 | 累计同步 {_syncService.TotalSynced} 条";
        }

        private void SetSyncInputsEnabled(bool enabled)
        {
            TxtRemoteServer.IsEnabled = enabled;
            TxtRemoteDb.IsEnabled = enabled;
            TxtRemoteUser.IsEnabled = enabled;
            TxtRemotePassword.IsEnabled = enabled;
            TxtSyncInterval.IsEnabled = enabled;
            BtnTestConn.IsEnabled = enabled;
        }

        private async void SyncTimer_Tick(object? sender, EventArgs e)
        {
            await ExecuteSyncAsync();
        }

        private async Task ExecuteSyncAsync()
        {
            if (_isSyncing) return;
            _isSyncing = true;

            try
            {
                var (records, _) = await _service.QueryAlarmsAsync();
                var operatorMessages = records.Where(r => r.Typename == "操作员消息").ToList();
                int count = await _syncService.SyncRecordsAsync(operatorMessages);
                string lastTime = _syncService.LastSyncTime?.ToString("HH:mm:ss") ?? "-";
                TxtSyncStatus.Text = $"同步运行中 | 上次: {lastTime} | 本次新增: {count} | 累计: {_syncService.TotalSynced} 条";
            }
            catch (Exception ex)
            {
                TxtSyncStatus.Text = "同步出错: " + ex.Message;
            }
            finally
            {
                _isSyncing = false;
            }
        }

        #endregion

        #region TCP 数据转发

        /// <summary>
        /// 从 SQLite 加载所有设置到 UI
        /// </summary>
        private void LoadAllSettings()
        {
            try
            {
                // WinCC 报警查询设置
                TxtServer.Text = _settings.Get("Alarm.Server", @".\WinCC");
                TxtView.Text = _settings.Get("Alarm.View", "AlgViewChs");

                // SQL Server 同步设置
                TxtRemoteServer.Text = _settings.Get("Sync.RemoteServer", "192.168.0.224");
                TxtRemoteDb.Text = _settings.Get("Sync.Database", "WinccData");
                TxtRemoteUser.Text = _settings.Get("Sync.Username", "sa");
                TxtRemotePassword.Password = _settings.Get("Sync.Password", "");
                TxtSyncInterval.Text = _settings.GetInt("Sync.Interval", 60).ToString();

                // TCP 转发设置（优先从 SQLite 读取，fallback 到 appsettings.json）
                var jsonSettings = LoadForwarderSettingsFromJson();
                TxtTcpPort.Text = _settings.GetInt("Forwarder.TcpPort", jsonSettings.TcpPort).ToString();
                TxtWorkerCount.Text = _settings.GetInt("Forwarder.WorkerCount", jsonSettings.WorkerCount).ToString();
                TxtCollectionInterval.Text = _settings.GetInt("Forwarder.CollectionInterval", jsonSettings.CollectionIntervalMs).ToString();
                ChkChangeDetection.IsChecked = _settings.GetBool("Forwarder.ChangeDetection", jsonSettings.ChangeDetection);
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "加载设置失败: " + ex.Message;
            }
        }

        /// <summary>
        /// 保存所有 UI 设置到 SQLite
        /// </summary>
        private void SaveAllSettings()
        {
            try
            {
                // WinCC 报警查询设置
                _settings.Set("Alarm.Server", TxtServer.Text.Trim());
                _settings.Set("Alarm.View", TxtView.Text.Trim());

                // SQL Server 同步设置
                _settings.Set("Sync.RemoteServer", TxtRemoteServer.Text.Trim());
                _settings.Set("Sync.Database", TxtRemoteDb.Text.Trim());
                _settings.Set("Sync.Username", TxtRemoteUser.Text.Trim());
                _settings.Set("Sync.Password", TxtRemotePassword.Password);
                _settings.Set("Sync.Interval", TxtSyncInterval.Text.Trim());

                // TCP 转发设置
                _settings.Set("Forwarder.TcpPort", TxtTcpPort.Text.Trim());
                _settings.Set("Forwarder.WorkerCount", TxtWorkerCount.Text.Trim());
                _settings.Set("Forwarder.CollectionInterval", TxtCollectionInterval.Text.Trim());
                _settings.Set("Forwarder.ChangeDetection", (ChkChangeDetection.IsChecked == true).ToString());
            }
            catch { }
        }

        private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            SaveAllSettings();
        }

        /// <summary>
        /// 从 appsettings.json 加载转发设置（作为默认值 fallback）
        /// </summary>
        private ForwarderSettings LoadForwarderSettingsFromJson()
        {
            var settings = new ForwarderSettings();
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "appsettings.json");
                if (File.Exists(path))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(path));
                    if (doc.RootElement.TryGetProperty("winccForwarder", out var section))
                    {
                        settings = JsonSerializer.Deserialize<ForwarderSettings>(section.GetRawText(), new JsonSerializerOptions
                        {
                            PropertyNameCaseInsensitive = true
                        }) ?? settings;
                    }
                }
            }
            catch { }
            return settings;
        }

        private void BtnStartForwarder_Click(object sender, RoutedEventArgs e)
        {
            if (_forwarderService != null) return;

            var settings = LoadForwarderSettingsFromJson();

            if (int.TryParse(TxtTcpPort.Text.Trim(), out int port))
                settings.TcpPort = port;
            if (int.TryParse(TxtWorkerCount.Text.Trim(), out int workers))
                settings.WorkerCount = workers;
            if (int.TryParse(TxtCollectionInterval.Text.Trim(), out int interval))
                settings.CollectionIntervalMs = interval;
            settings.ChangeDetection = ChkChangeDetection.IsChecked == true;

            _forwarderService = new WinccCollectionService(settings);
            _forwarderService.StatusChanged += (s, msg) => SafeUpdateUI(() => TxtForwarderStatus.Text = msg);
            _forwarderService.ErrorOccurred += (s, msg) => SafeUpdateUI(() => TxtForwarderStatus.Text = "错误: " + msg);
            _forwarderService.LogMessage += (s, msg) => SafeUpdateUI(() => TxtForwarderStatus.Text = msg);

            _forwarderService.Start();
            BtnStartForwarder.IsEnabled = false;
            BtnStopForwarder.IsEnabled = true;
            SetForwarderInputsEnabled(false);
            TxtForwarderStatus.Text = $"转发已启动 (TCP:{settings.TcpPort}, Workers:{settings.WorkerCount})";
        }

        private async void BtnStopForwarder_Click(object sender, RoutedEventArgs e)
        {
            if (_forwarderService != null)
            {
                BtnStopForwarder.IsEnabled = false;
                TxtForwarderStatus.Text = "正在停止...";
                await _forwarderService.StopAsync();
                _forwarderService = null;
                BtnStartForwarder.IsEnabled = true;
                SetForwarderInputsEnabled(true);
                TxtForwarderStatus.Text = "转发已停止";
            }
        }

        private void SetForwarderInputsEnabled(bool enabled)
        {
            TxtTcpPort.IsEnabled = enabled;
            TxtWorkerCount.IsEnabled = enabled;
            TxtCollectionInterval.IsEnabled = enabled;
            ChkChangeDetection.IsEnabled = enabled;
        }

        #endregion

        /// <summary>
        /// 安全更新 UI，避免窗口关闭/隐藏后 Dispatcher 异常传播到后台线程
        /// </summary>
        private void SafeUpdateUI(Action action)
        {
            try
            {
                Dispatcher.BeginInvoke(action);
            }
            catch { }
        }

        public async Task CleanupAsync()
        {
            _syncTimer.Stop();
            if (_forwarderService != null)
            {
                await _forwarderService.StopAsync();
                _forwarderService = null;
            }
        }
    }
}
