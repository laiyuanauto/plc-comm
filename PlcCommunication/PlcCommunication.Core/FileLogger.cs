using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace PlcCommunication.Core;

public static class FileLogger
{
    private static readonly ConcurrentQueue<string> _queue;

    private static readonly string _logPath;

    private static readonly Task _writeTask;

    private static readonly CancellationTokenSource _cts;

    static FileLogger()
    {
        _queue = new ConcurrentQueue<string>();
        _cts = new CancellationTokenSource();
        _logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "plc_debug.log");
        _writeTask = Task.Run((Func<Task?>)WriteLoop);
    }

    public static void Log(string message)
    {
        string item = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}";
        _queue.Enqueue(item);
    }

    public static void Log(string category, string message)
    {
        Log("[" + category + "] " + message);
    }

    private static async Task WriteLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                if (!_queue.TryDequeue(out string? result))
                {
                    await Task.Delay(200);
                    continue;
                }
                await File.AppendAllTextAsync(_logPath, result + Environment.NewLine);
                List<string> list = new List<string>();
                while (_queue.TryDequeue(out string? result2))
                {
                    list.Add(result2);
                }
                if (list.Count > 0)
                {
                    await File.AppendAllLinesAsync(_logPath, list);
                }
            }
            catch
            {
                await Task.Delay(1000);
            }
        }
    }
}
