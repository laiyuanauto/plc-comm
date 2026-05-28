using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace WinCCAlarmViewer
{
    /// <summary>
    /// WinCC COM 工作线程，在独立的 STA 线程中操作 COM 对象
    /// </summary>
    internal class ComWorker : IDisposable
    {
        private enum WorkCommand
        {
            None,
            Connect,
            Disconnect,
            Read,
            Write,
            CheckConnection
        }

        private readonly Thread _thread;
        private readonly ManualResetEventSlim _workEvent = new(initialState: false);
        private readonly ManualResetEventSlim _doneEvent = new(initialState: true);

        private object? _runtime;
        private object? _tagsCollection;

        // Tag COM 对象缓存：避免每次读取都通过 InvokeMember("Item") 查找
        private readonly Dictionary<string, object> _tagObjectCache = new();

        private volatile bool _running = true;
        private volatile bool _isFaulted;
        private bool _disposed;

        private volatile WorkCommand _command;
        private List<string> _readTags = new();
        private readonly Dictionary<string, object?> _results = new();

        private string _writeTagName = string.Empty;
        private object? _writeValue;
        private volatile bool _writeSuccess;
        private volatile bool _connectionValid;

        private const int ComBatchSize = 500;

        public int WorkerId { get; }
        public bool IsFaulted => _isFaulted;
        public Dictionary<string, object?> Results => _results;
        public bool WriteSuccess => _writeSuccess;
        public bool ConnectionValid => _connectionValid;

        public ComWorker(int workerId)
        {
            WorkerId = workerId;
            _thread = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = $"ComWorker-{workerId}"
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        private void WorkerLoop()
        {
            while (_running)
            {
                _workEvent.Wait();
                _workEvent.Reset();
                if (!_running) break;

                try
                {
                    switch (_command)
                    {
                        case WorkCommand.Connect:
                            DoConnect();
                            break;
                        case WorkCommand.Disconnect:
                            DoDisconnect();
                            break;
                        case WorkCommand.Read:
                            DoRead();
                            break;
                        case WorkCommand.Write:
                            DoWrite();
                            break;
                        case WorkCommand.CheckConnection:
                            DoCheckConnection();
                            break;
                    }
                }
                catch (Exception)
                {
                    _isFaulted = true;
                }
                finally
                {
                    _command = WorkCommand.None;
                    try { _doneEvent.Set(); } catch (ObjectDisposedException) { }
                }
            }
            ReleaseAllComObjects();
        }

        private void DoConnect()
        {
            try
            {
                LogToFile($"Worker-{WorkerId}: 开始连接...");

                if (!WinccComClient.IsWinccRuntimeRunning())
                {
                    LogToFile($"Worker-{WorkerId}: WinCC Runtime 进程未运行");
                    _isFaulted = true;
                    return;
                }

                LogToFile($"Worker-{WorkerId}: GetTypeFromProgID...");
                var comType = Type.GetTypeFromProgID("CCHMIRUNTIME.HMIRuntime");
                if (comType == null)
                {
                    LogToFile($"Worker-{WorkerId}: COM 类型未找到");
                    _isFaulted = true;
                    return;
                }

                LogToFile($"Worker-{WorkerId}: CreateInstance...");
                _runtime = Activator.CreateInstance(comType);
                if (_runtime == null)
                {
                    LogToFile($"Worker-{WorkerId}: 创建实例失败");
                    _isFaulted = true;
                    return;
                }

                LogToFile($"Worker-{WorkerId}: 获取 Tags 集合...");
                _tagsCollection = _runtime.GetType().InvokeMember("Tags", BindingFlags.GetProperty, null, _runtime, null);
                if (_tagsCollection == null)
                {
                    LogToFile($"Worker-{WorkerId}: Tags 集合为空");
                    ReleaseAllComObjects();
                    _isFaulted = true;
                    return;
                }

                LogToFile($"Worker-{WorkerId}: 测试读取 Connect...");
                try
                {
                    ReadTagValue("Connect");
                }
                catch (Exception ex)
                {
                    LogToFile($"Worker-{WorkerId}: 测试读取失败: {ex.Message}");
                    ReleaseAllComObjects();
                    _isFaulted = true;
                    return;
                }

                LogToFile($"Worker-{WorkerId}: 连接成功");
                _isFaulted = false;
            }
            catch (Exception ex)
            {
                LogToFile($"Worker-{WorkerId}: 连接异常: {ex.GetType().Name} - {ex.Message}");
                ReleaseAllComObjects();
                _isFaulted = true;
            }
        }

        private static void LogToFile(string message)
        {
            try
            {
                var path = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "com_debug.log");
                System.IO.File.AppendAllText(path, $"[{DateTime.Now:HH:mm:ss.fff}] {message}\n");
            }
            catch { }
        }

        private void DoDisconnect()
        {
            ReleaseTagCache();
            ReleaseAllComObjects();
            _isFaulted = false;
        }

        private object? ReadTagValue(string tagName)
        {
            if (_tagsCollection == null)
                throw new InvalidOperationException("Tags collection not initialized");

            object? tagObj = null;
            try
            {
                tagObj = _tagsCollection.GetType().InvokeMember("Item", BindingFlags.GetProperty, null, _tagsCollection, new object[] { tagName });
                var result = tagObj!.GetType().InvokeMember("Read", BindingFlags.InvokeMethod, null, tagObj, null);

                // COM 返回的值如果是 COM 对象也需要释放，基础类型（int/double/string/bool）无需释放
                if (result != null && Marshal.IsComObject(result))
                {
                    try
                    {
                        // 尝试提取实际值后释放 COM 包装
                        var unwrapped = result.ToString();
                        Marshal.ReleaseComObject(result);
                        return unwrapped;
                    }
                    catch
                    {
                        try { Marshal.ReleaseComObject(result); } catch { }
                        return null;
                    }
                }
                return result;
            }
            finally
            {
                if (tagObj != null)
                {
                    try { Marshal.ReleaseComObject(tagObj); } catch { }
                }
            }
        }

        private void DoRead()
        {
            _results.Clear();
            if (_runtime == null || _tagsCollection == null)
            {
                _isFaulted = true;
                return;
            }

            LogToFile($"Worker-{WorkerId}: DoRead 开始，{_readTags.Count} 个变量");

            int count = 0;
            foreach (var tagName in _readTags)
            {
                try
                {
                    // 不缓存 Tag COM 对象，每次重新获取并释放，避免 native crash
                    var value = ReadTagValue(tagName);
                    _results[tagName] = value;
                }
                catch (TargetInvocationException ex) when (ex.InnerException is COMException)
                {
                    LogToFile($"Worker-{WorkerId}: COM 异常 '{tagName}': {ex.InnerException.Message}");
                    _isFaulted = true;
                    break;
                }
                catch (COMException ex)
                {
                    LogToFile($"Worker-{WorkerId}: COM 异常 '{tagName}': {ex.Message}");
                    _isFaulted = true;
                    break;
                }
                catch (Exception ex)
                {
                    LogToFile($"Worker-{WorkerId}: 读取异常 '{tagName}': {ex.GetType().Name} - {ex.Message}");
                    _results[tagName] = null;
                }

                count++;
                if (count % ComBatchSize == 0)
                    Thread.Yield();
            }
            LogToFile($"Worker-{WorkerId}: DoRead 完成，{_results.Count} 个结果");
        }

        private void DoWrite()
        {
            _writeSuccess = false;
            if (_runtime == null || _tagsCollection == null)
            {
                _isFaulted = true;
                return;
            }

            object? tagObj = null;
            try
            {
                var actualValue = ConvertFromJsonElement(_writeValue);
                tagObj = _tagsCollection.GetType().InvokeMember("Item", BindingFlags.GetProperty, null, _tagsCollection, new object[] { _writeTagName });
                tagObj!.GetType().InvokeMember("Write", BindingFlags.InvokeMethod, null, tagObj, new object[] { actualValue });
                _writeSuccess = true;
            }
            catch (TargetInvocationException ex) when (ex.InnerException is COMException)
            {
                _isFaulted = true;
            }
            catch (COMException)
            {
                _isFaulted = true;
            }
            catch
            {
                _writeSuccess = false;
            }
            finally
            {
                if (tagObj != null)
                {
                    try { Marshal.ReleaseComObject(tagObj); } catch { }
                }
            }
        }

        private void DoCheckConnection()
        {
            _connectionValid = false;
            if (_runtime == null || _tagsCollection == null)
            {
                _isFaulted = true;
                return;
            }
            try
            {
                ReadTagValue("Connect");
                _connectionValid = true;
            }
            catch
            {
                _connectionValid = false;
                _isFaulted = true;
            }
        }

        public void RequestConnect()
        {
            _doneEvent.Reset();
            _command = WorkCommand.Connect;
            _workEvent.Set();
        }

        public void RequestDisconnect()
        {
            _doneEvent.Reset();
            _command = WorkCommand.Disconnect;
            _workEvent.Set();
        }

        public void RequestRead(List<string> tags)
        {
            _readTags = tags;
            _doneEvent.Reset();
            _command = WorkCommand.Read;
            _workEvent.Set();
        }

        public void RequestWrite(string tagName, object value)
        {
            _writeTagName = tagName;
            _writeValue = value;
            _doneEvent.Reset();
            _command = WorkCommand.Write;
            _workEvent.Set();
        }

        public void RequestCheckConnection()
        {
            _doneEvent.Reset();
            _command = WorkCommand.CheckConnection;
            _workEvent.Set();
        }

        public bool WaitCompletion(int timeoutMs = -1)
        {
            return _doneEvent.Wait(timeoutMs);
        }

        private void ReleaseTagCache()
        {
            foreach (var tagObj in _tagObjectCache.Values)
            {
                try { Marshal.ReleaseComObject(tagObj); } catch { }
            }
            _tagObjectCache.Clear();
        }

        private void ReleaseAllComObjects()
        {
            if (_tagsCollection != null)
            {
                try { Marshal.FinalReleaseComObject(_tagsCollection); } catch { }
                _tagsCollection = null;
            }
            if (_runtime != null)
            {
                try { Marshal.FinalReleaseComObject(_runtime); } catch { }
                _runtime = null;
            }
        }

        private static object ConvertFromJsonElement(object? value)
        {
            if (value == null) return 0;
            if (value is not JsonElement element) return value;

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

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                _running = false;
                _workEvent.Set();
                bool exited = _thread.Join(5000);
                if (exited)
                {
                    // 线程已确认退出，安全释放同步对象
                    _workEvent.Dispose();
                    _doneEvent.Dispose();
                }
                // 若线程仍卡在 COM 调用中（未在 5 秒内退出），不释放同步对象，
                // 让后台线程能安全收尾。对象会在进程退出时由 OS 回收。
            }
        }
    }
}
