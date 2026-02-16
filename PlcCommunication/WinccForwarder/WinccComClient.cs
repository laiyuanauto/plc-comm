using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace WinccForwarder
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

        public bool IsConnected => _isConnected;

        public event EventHandler<string>? StatusChanged;
        public event EventHandler<string>? ErrorOccurred;

        /// <summary>
        /// 连接到 WinCC Runtime
        /// </summary>
        public bool Connect()
        {
            lock (_lockObject)
            {
                try
                {
                    var comType = Type.GetTypeFromProgID("CCHMIRUNTIME.HMIRuntime");
                    if (comType == null)
                    {
                        ErrorOccurred?.Invoke(this, "未找到 WinCC Runtime COM 组件，请确认已安装 WinCC");
                        return false;
                    }

                    _runtime = Activator.CreateInstance(comType);
                    if (_runtime == null)
                    {
                        ErrorOccurred?.Invoke(this, "无法创建 HMIRuntime 实例");
                        return false;
                    }

                    // 尝试读取 "Connect" 变量验证 Runtime 是否运行
                    try
                    {
                        _runtime.Tags["Connect"].Read();
                    }
                    catch
                    {
                        ErrorOccurred?.Invoke(this, "WinCC Runtime 未运行或缺少 'Connect' 变量");
                        ReleaseComObject();
                        return false;
                    }

                    _isConnected = true;
                    StatusChanged?.Invoke(this, "已连接到 WinCC Runtime");
                    return true;
                }
                catch (Exception ex)
                {
                    ErrorOccurred?.Invoke(this, $"连接 WinCC 失败: {ex.Message}");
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
                StatusChanged?.Invoke(this, "已断开 WinCC 连接");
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

                try
                {
                    object value = _runtime.Tags[tagName].Read();
                    _valueCache[tagName] = value;
                    return value;
                }
                catch (Exception ex)
                {
                    ErrorOccurred?.Invoke(this, $"读取变量 '{tagName}' 失败: {ex.Message}");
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
                        ErrorOccurred?.Invoke(this, $"读取变量 '{tagName}' 失败: {ex.Message}");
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
                    ErrorOccurred?.Invoke(this, $"写入变量 '{tagName}' 失败: {ex.Message}");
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
