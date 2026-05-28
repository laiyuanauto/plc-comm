using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InfluxDB.Client;
using InfluxDB.Client.Api.Domain;
using InfluxDB.Client.Writes;

namespace PlcCommunication.Core;

public class InfluxDbForwardService : IDisposable
{
    private InfluxDBClient? _client;

    private InfluxDbConfig? _config;

    private CancellationTokenSource? _cts;

    private Task? _writeTask;

    private bool _isRunning;

    private bool _disposed;

    private readonly ConcurrentDictionary<string, VariableData> _snapshotBuffer = new ConcurrentDictionary<string, VariableData>();

    public bool IsRunning => _isRunning;

    public long WrittenPointCount { get; private set; }

    public DateTime? LastWriteTime { get; private set; }

    public event EventHandler<string>? StatusChanged;

    public event EventHandler<string>? ErrorOccurred;

    public async Task StartAsync(InfluxDbConfig config)
    {
        if (_isRunning)
        {
            return;
        }
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _cts = new CancellationTokenSource();
        try
        {
            _client = new InfluxDBClient(config.Url, config.Token);
            if (!(await _client.PingAsync()))
            {
                throw new Exception("InfluxDB 连接失败，请检查地址和 Token");
            }
            _isRunning = true;
            _writeTask = Task.Run(() => WriteLoopAsync(_cts.Token));
            StatusChanged?.Invoke(this, $"InfluxDB 服务已启动，地址: {config.Url}，写入间隔: {config.WriteIntervalSeconds}秒");
        }
        catch (Exception ex)
        {
            _client?.Dispose();
            _client = null;
            _isRunning = false;
            ErrorOccurred?.Invoke(this, "启动 InfluxDB 服务失败: " + ex.Message);
            throw;
        }
    }

    public async Task StopAsync()
    {
        if (!_isRunning)
        {
            return;
        }
        try
        {
            _cts?.Cancel();
            if (_writeTask != null)
            {
                try
                {
                    await _writeTask;
                }
                catch (OperationCanceledException)
                {
                }
            }
            _client?.Dispose();
            _client = null;
            _snapshotBuffer.Clear();
            _isRunning = false;
            StatusChanged?.Invoke(this, "InfluxDB 服务已停止");
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, "停止 InfluxDB 服务失败: " + ex.Message);
        }
    }

    public void PushData(List<VariableData> variables)
    {
        if (!_isRunning || variables == null || variables.Count == 0)
        {
            return;
        }
        foreach (VariableData v in variables)
        {
            if (v.Value != null)
            {
                string key = v.StationName + "/" + v.Address;
                _snapshotBuffer.AddOrUpdate(key, v, (string _, VariableData _) => v);
            }
        }
    }

    private async Task WriteLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(_config!.WriteIntervalSeconds), ct);
                if (_snapshotBuffer.IsEmpty)
                {
                    continue;
                }
                List<VariableData> list = new List<VariableData>();
                foreach (string item in _snapshotBuffer.Keys.ToList())
                {
                    if (_snapshotBuffer.TryRemove(item, out VariableData? value))
                    {
                        list.Add(value);
                    }
                }
                if (list.Count == 0)
                {
                    continue;
                }
                DateTime utcNow = DateTime.UtcNow;
                List<PointData> points = new List<PointData>();
                foreach (VariableData item2 in list)
                {
                    PointData point = PointData.Measurement("plc_variable")
                        .Tag("station", item2.StationName ?? "unknown")
                        .Tag("project", item2.ProjectName ?? "unknown")
                        .Tag("address", item2.Address ?? "unknown")
                        .Tag("name", item2.Name ?? "unknown")
                        .Tag("dataType", item2.DataType ?? "unknown")
                        .Timestamp(utcNow, WritePrecision.S);
                    point = AddFieldValue(point, item2);
                    points.Add(point);
                }
                await _client!.GetWriteApiAsync().WritePointsAsync(points, _config.Bucket, _config.Organization, ct);
                WrittenPointCount += points.Count;
                LastWriteTime = DateTime.Now;
                StatusChanged?.Invoke(this, $"InfluxDB 写入完成: {points.Count} 个点位, 总计: {WrittenPointCount}");
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(this, "InfluxDB 写入失败: " + ex.Message);
            }
        }
    }

    private static PointData AddFieldValue(PointData point, VariableData v)
    {
        if (v.Value == null)
        {
            return point.Field("value", 0.0);
        }
        try
        {
            switch (v.DataType)
            {
                case "Bit":
                {
                    bool flag = Convert.ToBoolean(v.Value);
                    return point.Field("value", flag ? 1.0 : 0.0);
                }
                case "Word":
                case "Byte":
                case "DWord":
                {
                    long value = Convert.ToInt64(v.Value);
                    return point.Field("value", value);
                }
                case "Int":
                case "DInt":
                {
                    long value2 = Convert.ToInt64(v.Value);
                    return point.Field("value", value2);
                }
                case "Real":
                {
                    double value3 = Convert.ToDouble(v.Value);
                    return point.Field("value", value3);
                }
                case "String":
                    return point.Field("value_string", v.Value.ToString() ?? "");
                default:
                {
                    if (double.TryParse(v.Value.ToString(), out var result))
                    {
                        return point.Field("value", result);
                    }
                    return point.Field("value_string", v.Value.ToString() ?? "");
                }
            }
        }
        catch
        {
            return point.Field("value_string", v.Value.ToString() ?? "");
        }
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            if (disposing)
            {
                StopAsync().GetAwaiter().GetResult();
                _cts?.Dispose();
            }
            _disposed = true;
        }
    }
}
