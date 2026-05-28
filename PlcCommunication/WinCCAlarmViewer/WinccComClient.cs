using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace WinCCAlarmViewer
{
    /// <summary>
    /// WinCC COM 客户端，通过 HMIRuntime COM 组件读写 WinCC 变量
    /// </summary>
    public class WinccComClient : IDisposable
    {
        private dynamic? _runtime;
        private readonly object _lockObject = new();
        private readonly ConcurrentDictionary<string, object?> _valueCache = new();
        private bool _isConnected;
        private bool _disposed;

        // WinCC 相关进程名关键字（模糊匹配，不区分大小写）
        // 不同 WinCC 版本进程名不同，例如：
        //   CCRtsLoader_x64, CCRuntimeLoader, CCProjectMgr, CCProjMgr,
        //   WinCCExplorer, CCDmRuntimePersistence, CCRTSvrEng, HmiRuntime 等
        // 只检查 Runtime 相关进程，不包含 WinCCExplorer/CCProjectMgr（工程管理器不代表 Runtime 在运行）
        private static readonly string[] WinccProcessKeywords =
        {
            "CCRtsLoader",      // WinCC Runtime Loader (CCRtsLoader_x64 等)
            "CCRuntimeLoader",  // WinCC V7 Runtime Loader
            "CCRTSvrEng",       // WinCC Runtime Server Engine
            "HmiRuntime",       // WinCC Professional (TIA Portal)
            "HmiRtm",           // WinCC Professional Runtime
        };

        public bool IsConnected => _isConnected;

        public event EventHandler<string>? StatusChanged;
        public event EventHandler<string>? ErrorOccurred;

        /// <summary>
        /// 检查 WinCC Runtime 进程是否正在运行。
        /// 使用关键字模糊匹配进程名，兼容不同 WinCC 版本。
        /// 必须在 COM 调用前检查，否则 COM 调用会触发不可捕获的 AccessViolationException (0xC0000005)。
        /// </summary>
        public static bool IsWinccRuntimeRunning()
        {
            try
            {
                var allProcesses = Process.GetProcesses();
                try
                {
                    foreach (var proc in allProcesses)
                    {
                        var procName = proc.ProcessName;
                        foreach (var keyword in WinccProcessKeywords)
                        {
                            if (procName.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                                return true;
                        }
                    }
                    return false;
                }
                finally
                {
                    foreach (var p in allProcesses) p.Dispose();
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 连接到 WinCC Runtime
        /// </summary>
        public bool Connect()
        {
            lock (_lockObject)
            {
                try
                {
                    // 先检查 WinCC Runtime 进程是否运行，避免 COM 调用导致 AccessViolationException 崩溃
                    if (!IsWinccRuntimeRunning())
                    {
                        RaiseError("WinCC Runtime 进程未运行，请先启动 WinCC Runtime");
                        return false;
                    }

                    var comType = Type.GetTypeFromProgID("CCHMIRUNTIME.HMIRuntime");
                    if (comType == null)
                    {
                        RaiseError("未找到 WinCC Runtime COM 组件，请确认已安装 WinCC");
                        return false;
                    }

                    _runtime = Activator.CreateInstance(comType);
                    if (_runtime == null)
                    {
                        RaiseError("无法创建 HMIRuntime 实例");
                        return false;
                    }

                    // 尝试读取 "Connect" 变量验证 Runtime 是否运行
                    try
                    {
                        _runtime.Tags["Connect"].Read();
                    }
                    catch
                    {
                        RaiseError("WinCC Runtime 未运行或缺少 'Connect' 变量");
                        ReleaseComObject();
                        return false;
                    }

                    _isConnected = true;
                    RaiseStatus("已连接到 WinCC Runtime");
                    return true;
                }
                catch (Exception ex)
                {
                    RaiseError($"连接 WinCC 失败: {ex.Message}");
                    ReleaseComObject();
                    return false;
                }
            }
        }

        /// <summary>
        /// 断开连接
        /// </summary>
        public void Disconnect()
        {
            lock (_lockObject)
            {
                _isConnected = false;
                _valueCache.Clear();
                ReleaseComObject();
                RaiseStatus("已断开 WinCC 连接");
            }
        }

        /// <summary>
        /// 读取单个变量
        /// </summary>
        public object? ReadTag(string tagName)
        {
            lock (_lockObject)
            {
                if (!_isConnected || _runtime == null)
                    return null;

                // 检查 WinCC Runtime 进程是否仍在运行
                if (!IsWinccRuntimeRunning())
                {
                    _isConnected = false;
                    ReleaseComObject();
                    RaiseError("WinCC Runtime 进程已停止");
                    return null;
                }

                try
                {
                    object value = _runtime.Tags[tagName].Read();
                    _valueCache[tagName] = value;
                    return value;
                }
                catch (Exception ex)
                {
                    RaiseError($"读取变量 '{tagName}' 失败: {ex.Message}");
                    return null;
                }
            }
        }

        /// <summary>
        /// 批量读取变量
        /// </summary>
        public Dictionary<string, object?> ReadTags(IEnumerable<string> tagNames)
        {
            var results = new Dictionary<string, object?>();
            lock (_lockObject)
            {
                if (!_isConnected || _runtime == null)
                    return results;

                // 检查 WinCC Runtime 进程是否仍在运行
                if (!IsWinccRuntimeRunning())
                {
                    _isConnected = false;
                    ReleaseComObject();
                    RaiseError("WinCC Runtime 进程已停止");
                    return results;
                }

                foreach (var tagName in tagNames)
                {
                    try
                    {
                        object value = _runtime.Tags[tagName].Read();
                        results[tagName] = value;
                        _valueCache[tagName] = value;
                    }
                    catch (Exception ex)
                    {
                        results[tagName] = null;
                        RaiseError($"读取变量 '{tagName}' 失败: {ex.Message}");
                    }
                }
            }
            return results;
        }

        /// <summary>
        /// 写入变量
        /// </summary>
        public bool WriteTag(string tagName, object value)
        {
            lock (_lockObject)
            {
                if (!_isConnected || _runtime == null)
                    return false;

                if (!IsWinccRuntimeRunning())
                {
                    _isConnected = false;
                    ReleaseComObject();
                    RaiseError("WinCC Runtime 进程已停止");
                    return false;
                }

                try
                {
                    // System.Text.Json 反序列化 object 时会生成 JsonElement，COM 无法处理
                    var actualValue = ConvertFromJsonElement(value);
                    _runtime.Tags[tagName].Write(actualValue);
                    _valueCache[tagName] = actualValue;
                    return true;
                }
                catch (Exception ex)
                {
                    RaiseError($"写入变量 '{tagName}' 失败: {ex.Message}");
                    return false;
                }
            }
        }

        /// <summary>
        /// 将 JsonElement 转换为 COM 可识别的 .NET 基础类型
        /// </summary>
        private static object ConvertFromJsonElement(object value)
        {
            if (value is not JsonElement element)
                return value;

            return element.ValueKind switch
            {
                JsonValueKind.Number when element.TryGetInt32(out int i) => i,
                JsonValueKind.Number when element.TryGetInt64(out long l) => l,
                JsonValueKind.Number when element.TryGetDouble(out double d) => d,
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String => element.GetString() ?? string.Empty,
                _ => element.ToString()
            };
        }

        /// <summary>
        /// 检查连接是否有效
        /// </summary>
        public bool CheckConnection()
        {
            lock (_lockObject)
            {
                if (_runtime == null) return false;

                if (!IsWinccRuntimeRunning())
                {
                    _isConnected = false;
                    ReleaseComObject();
                    return false;
                }

                try
                {
                    _runtime.Tags["Connect"].Read();
                    return true;
                }
                catch
                {
                    _isConnected = false;
                    return false;
                }
            }
        }

        private void ReleaseComObject()
        {
            if (_runtime != null)
            {
                try
                {
                    Marshal.FinalReleaseComObject(_runtime);
                }
                catch { }
                _runtime = null;
            }
        }

        private void RaiseStatus(string msg)
        {
            try { StatusChanged?.Invoke(this, msg); } catch { }
        }

        private void RaiseError(string msg)
        {
            try { ErrorOccurred?.Invoke(this, msg); } catch { }
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                Disconnect();
            }
        }
    }
}
