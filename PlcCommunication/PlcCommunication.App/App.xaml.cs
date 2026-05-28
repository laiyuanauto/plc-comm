using System.Drawing;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace PlcCommunication.App;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    private static Mutex? _mutex;
    private Forms.NotifyIcon? _notifyIcon;
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        // 单例检查
        const string mutexName = "PlcCommunication_SingleInstance_Mutex";
        _mutex = new Mutex(true, mutexName, out bool createdNew);

        if (!createdNew)
        {
            MessageBox.Show("程序已经在运行中！", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        Trace.Listeners.Clear();
        Console.SetOut(TextWriter.Null);
        Console.SetError(TextWriter.Null);

        base.OnStartup(e);

        // 捕获UI线程未处理的异常
        DispatcherUnhandledException += App_DispatcherUnhandledException;

        // 捕获非UI线程未处理的异常
        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;

        // 捕获Task中未处理的异常
        TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;

        // 显示登录窗口
        var loginWindow = new LoginWindow();
        if (loginWindow.ShowDialog() != true || !loginWindow.LoginSucceeded)
        {
            Shutdown();
            return;
        }

        // 初始化系统托盘图标
        InitializeNotifyIcon();

        // 创建并显示主窗口
        _mainWindow = new MainWindow();
        _mainWindow.Closing += MainWindow_Closing;
        Current.MainWindow = _mainWindow;
        _mainWindow.Show();
    }

    /// <summary>
    /// 初始化系统托盘图标
    /// </summary>
    private void InitializeNotifyIcon()
    {
        _notifyIcon = new Forms.NotifyIcon();

        // 加载图标
        try
        {
            var iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "favicon.ico");
            if (File.Exists(iconPath))
            {
                _notifyIcon.Icon = new Icon(iconPath);
            }
            else
            {
                // 使用默认图标
                _notifyIcon.Icon = SystemIcons.Application;
            }
        }
        catch
        {
            _notifyIcon.Icon = SystemIcons.Application;
        }

        _notifyIcon.Text = "PLC 通讯管理系统";
        _notifyIcon.Visible = true;

        // 创建右键菜单
        var contextMenu = new Forms.ContextMenuStrip();

        var showMenuItem = new Forms.ToolStripMenuItem("显示主窗口");
        showMenuItem.Click += (s, e) => ShowMainWindow();

        var exitMenuItem = new Forms.ToolStripMenuItem("退出程序");
        exitMenuItem.Click += (s, e) => ExitApplication();

        contextMenu.Items.Add(showMenuItem);
        contextMenu.Items.Add(new Forms.ToolStripSeparator());
        contextMenu.Items.Add(exitMenuItem);

        _notifyIcon.ContextMenuStrip = contextMenu;

        // 双击托盘图标显示主窗口
        _notifyIcon.DoubleClick += (s, e) => ShowMainWindow();
    }

    /// <summary>
    /// 主窗口关闭事件（最小化到托盘）
    /// </summary>
    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // 取消关闭，改为隐藏到托盘
        e.Cancel = true;
        _mainWindow?.Hide();

        // 显示气泡提示
        _notifyIcon?.ShowBalloonTip(2000, "PLC 通讯管理系统", "程序已最小化到系统托盘，双击图标可恢复窗口", Forms.ToolTipIcon.Info);
    }

    /// <summary>
    /// 显示主窗口
    /// </summary>
    private void ShowMainWindow()
    {
        if (_mainWindow != null)
        {
            _mainWindow.Show();
            _mainWindow.WindowState = WindowState.Normal;
            _mainWindow.Activate();
        }
    }

    /// <summary>
    /// 退出应用程序
    /// </summary>
    private void ExitApplication()
    {
        // 移除关闭事件处理，允许真正关闭
        if (_mainWindow != null)
        {
            _mainWindow.Closing -= MainWindow_Closing;

            // 清理 ViewModel 后台资源（PLC 连接、转发服务等）
            if (_mainWindow.DataContext is ViewModels.MainViewModel viewModel)
            {
                viewModel.Cleanup();
            }
        }

        // 清理托盘图标
        if (_notifyIcon != null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
        }

        // 关闭应用程序（OnExit 会负责清理 Mutex）
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // 清理托盘图标
        if (_notifyIcon != null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
        }

        // 释放互斥体（只释放一次）
        if (_mutex != null)
        {
            try
            {
                _mutex.ReleaseMutex();
                _mutex.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // Mutex 已经被释放，忽略此异常
            }
            catch (ApplicationException)
            {
                // Mutex 不是所有者，也可能已经释放
            }
        }

        base.OnExit(e);
    }

    private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        string errorMessage = $"发生未处理的错误:\n{e.Exception.Message}";

        // 如果是通讯相关错误，给出更友好的提示
        if (e.Exception.Message.Contains("81-04"))
        {
            errorMessage = "PLC访问被拒绝 (81-04)\n\n可能的原因:\n1. S7-1200/1500 需要在TIA Portal中启用PUT/GET访问\n2. PLC防护级别设置过高";
        }
        else if (e.Exception.Message.Contains("Received") && e.Exception.Message.Contains("bytes"))
        {
            errorMessage = "PLC通讯错误\n\n可能的原因:\n1. PLC配置不正确\n2. 网络连接不稳定\n3. 地址格式不正确";
        }

        MessageBox.Show(errorMessage, "错误", MessageBoxButton.OK, MessageBoxImage.Error);

        // 标记异常已处理，防止程序崩溃
        e.Handled = true;
    }

    private void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            MessageBox.Show($"发生严重错误:\n{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void TaskScheduler_UnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        // 标记异常已观察，防止程序崩溃
        e.SetObserved();

        // 记录错误但不显示对话框（Task异常通常是后台操作）
        System.Diagnostics.Debug.WriteLine($"Task异常: {e.Exception?.Message}");
    }
}
