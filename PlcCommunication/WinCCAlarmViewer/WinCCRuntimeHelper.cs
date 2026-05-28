using System.Runtime.InteropServices;

namespace WinCCAlarmViewer
{
    /// <summary>
    /// WinCC Runtime COM 辅助类，提供低级别的 COM 互操作标签读取
    /// </summary>
    public static class WinCCRuntimeHelper
    {
        /// <summary>
        /// 在独立的 STA 线程中读取 WinCC 标签值（COM 要求 STA 线程模型）
        /// </summary>
        public static Task<object?> ReadTagAsync(string tagName)
        {
            var tcs = new TaskCompletionSource<object?>();
            var thread = new Thread(() =>
            {
                try
                {
                    var result = ReadTagInternal(tagName);
                    tcs.TrySetResult(result);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            })
            {
                IsBackground = true,
                Name = "WinCCRuntimeHelper-STA"
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return tcs.Task;
        }

        private static object? ReadTagInternal(string tagName)
        {
            // 先检查 WinCC Runtime 进程是否运行，避免 COM 调用触发不可捕获的 AccessViolationException
            if (!WinccComClient.IsWinccRuntimeRunning())
                throw new InvalidOperationException("WinCC Runtime 进程未运行，请先启动 WinCC Runtime。");

            dynamic? runtime = null;
            dynamic? tagObj = null;
            try
            {
                var comType = Type.GetTypeFromProgID("CCHMIRUNTIME.HMIRuntime");
                if (comType == null)
                    throw new InvalidOperationException("未找到 WinCC Runtime COM 组件 (CCHMIRUNTIME.HMIRuntime)，请确认已安装 WinCC。");

                runtime = Activator.CreateInstance(comType);
                if (runtime == null)
                    throw new InvalidOperationException("无法创建 HMIRuntime 实例。");

                tagObj = runtime.Tags[tagName];
                return tagObj.Read();
            }
            finally
            {
                if (tagObj != null)
                {
                    try { Marshal.ReleaseComObject(tagObj); } catch { }
                }
                if (runtime != null)
                {
                    try { Marshal.FinalReleaseComObject(runtime); } catch { }
                }
            }
        }

        public static async Task<string> ReadDatasourceNameAsync()
        {
            var result = await ReadTagAsync("@DatasourceNameRT");
            return result?.ToString()
                ?? throw new InvalidOperationException("读取 @DatasourceNameRT 返回空值。");
        }
    }
}
