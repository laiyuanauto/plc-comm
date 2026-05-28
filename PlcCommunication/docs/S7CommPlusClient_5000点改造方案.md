# S7CommPlusClient 5000 点高性能改造方案

## 1. 背景与目标

### 1.1 现状问题

当前 `S7CommPlusClient` 使用**单读连接 + 单写连接**的架构，在点位规模增长到 5000 时存在三个致命瓶颈：

| 问题 | 位置 | 影响 |
|------|------|------|
| 固定 8 秒超时 | `S7CommPlusClient.cs:202` | 5000 点读取需要 ~10-13s，**必定超时失败** |
| 串行读锁 | `S7CommPlusClient.cs:188` | `SemaphoreSlim(1,1)` 同一时刻只允许一个读操作，其他请求排队 3s 后放弃 |
| 连接池未启用 | `S7CommPlusClient.cs:52-67` | 仅创建 2 个 `S7CommPlusConnection`，未使用已实现的 `S7CommPlusConnectionPool` |

### 1.2 改造目标

- 单 PLC 稳定支撑 **5000 点**实时读写
- 采集周期 **≤ 2 秒**（当前约 10-13 秒）
- 保持 `IPlcClient` 接口不变，对上层调用透明
- 写入操作不阻塞读取，读取操作不阻塞写入

---

## 2. 协议层限制分析

### 2.1 S7Comm+ 协议约束

S7CommPlusDriver 底层协议受 PLC 固件限制，关键参数在连接建立时从 PLC 动态读取：

```
CommRessources:
├── TagsPerReadRequestMax  = 20   （每次读请求最多 20 个变量）
├── TagsPerWriteRequestMax = 20   （每次写请求最多 20 个变量）
├── PlcSubscriptionsMax           （最大订阅数）
├── PlcAttributesMax              （最大属性数）
└── SubscriptionMemoryMax         （订阅内存上限）
```

> 以上数值为 S7-1500 典型值，由 `CommRessources.ReadMax()` 在连接阶段从 PLC 读取。

### 2.2 5000 点请求拆分路径

```
ReadBatchAsync(5000 个变量)
  │
  ├─ 当前：S7CommPlusClient 按 BatchSize=100 分块（50 块）
  │   └─ 每块由 S7CommPlusConnection 按 TagsPerReadRequestMax=20 再拆
  │       └─ 每块 5 次 PLC 请求 → 总共 250 次 PLC 请求（串行）
  │
  └─ 改造后：直接交给 S7CommPlusConnectionPool（4 连接）
      ├─ 自动将 5000 均分为 4 份（每份 1250）
      ├─ 每份由独立连接处理，内部按 20 拆分（63 次请求）
      └─ 4 连接并行 → 总耗时 = 最慢那个连接的 63 次请求 ≈ 2.5s
```

### 2.3 性能预估对比

| 指标 | 当前（单连接） | 改造后（4 连接池） | 改造后（8 连接池） |
|------|--------------|-------------------|-------------------|
| PLC 请求总数 | 250 | 250 | 250 |
| 并行连接数 | 1 | 4 | 8 |
| 每连接请求数 | 250 | ~63 | ~32 |
| 单次请求耗时 | ~40ms | ~40ms | ~40ms |
| **读取总耗时** | **~10s** | **~2.5s** | **~1.3s** |
| 8s 超时 | 失败 | 通过 | 通过 |
| PLC CPU 负载 | 低 | 中 | 中偏高 |

> 单次请求耗时 ~40ms 包含：TLS 加解密 + TCP 往返 + PLC 处理。实际因网络质量和 PLC 负载波动，建议以 4 连接为默认值。

---

## 3. 改造设计

### 3.1 架构对比

**改造前：**

```
S7CommPlusClient
├── _readConn:  S7CommPlusConnection    ← 单读连接
├── _writeConn: S7CommPlusConnection    ← 单写连接
├── _readLock:  SemaphoreSlim(1,1)      ← 串行锁
├── _writeLock: SemaphoreSlim(1,1)      ← 串行锁
└── _addressCache: ConcurrentDictionary ← 地址缓存
```

**改造后：**

```
S7CommPlusClient
├── _pool: S7CommPlusConnectionPool(poolSize)  ← 多连接并行读写
├── _symbolConn: S7CommPlusConnection          ← 专用符号解析连接
├── _readLock:  SemaphoreSlim(1,1)             ← 保留，但超时调大
├── _writeLock: SemaphoreSlim(1,1)             ← 保留，但超时调大
└── _addressCache: ConcurrentDictionary        ← 地址缓存（不变）
```

### 3.2 连接策略

| 连接 | 用途 | 说明 |
|------|------|------|
| `_symbolConn` | 符号解析（`getPlcTagBySymbol`） | Browse 操作需要独立连接上下文，不能在池连接上混用 |
| `_pool` (N 个连接) | 批量读写 | 由 `S7CommPlusConnectionPool` 管理，自动分片并行 |

> 连接总数 = `poolSize + 1`（池连接 + 符号解析连接）。S7-1500 支持 16-32 个并发连接，4+1=5 远在安全范围内。

### 3.3 配置扩展

在 `PlcConnectionConfig` 中新增连接池大小配置：

```csharp
public class PlcConnectionConfig
{
    // ... 现有字段 ...

    /// <summary>
    /// S7Comm+ 连接池大小（并行连接数），默认 4。
    /// S7-1200 建议 2-4，S7-1500 建议 4-8。
    /// </summary>
    public int S7CommPlusPoolSize { get; set; } = 4;
}
```

对应 UI 界面在协议选择 S7COMM 时显示"连接池大小"输入框，数据库 `PlcConnections` 表新增 `S7CommPlusPoolSize INT DEFAULT 4` 字段。

---

## 4. 核心代码改造

### 4.1 改造文件清单

| 文件 | 改动内容 | 改动量 |
|------|----------|--------|
| `PlcCommunication.Core/S7CommPlusClient.cs` | 核心改造：连接池替代双连接、动态超时、去掉外层分块 | 大 |
| `PlcCommunication.Models/PlcConnection.cs` | 新增 `S7CommPlusPoolSize` 字段 | 小 |
| `PlcCommunication.App/MainWindow.xaml` | S7COMM 协议下显示连接池大小配置 | 小 |
| `PlcCommunication.App/ViewModels/MainViewModel.cs` | 传递连接池配置 | 小 |

### 4.2 S7CommPlusClient 改造详细设计

#### 4.2.1 字段变更

```csharp
// ====== 删除 ======
private S7CommPlusConnection? _readConn;
private S7CommPlusConnection? _writeConn;

// ====== 新增 ======
private S7CommPlusConnectionPool? _pool;
private S7CommPlusConnection? _symbolConn;  // 专用于符号解析
```

#### 4.2.2 ConnectAsync 改造

```csharp
public async Task<bool> ConnectAsync()
{
    await _connectLock.WaitAsync().ConfigureAwait(false);
    try
    {
        if (IsConnected) return true;
        await DisconnectInternalAsync(clearCache: false).ConfigureAwait(false);

        var timeoutMs = Math.Max(OperationTimeoutMs, _config.Timeout * 3);
        return await RunWithTimeout(() =>
        {
            // 1. 创建符号解析专用连接
            var symbolConn = new S7CommPlusConnection();
            int symbolResult = symbolConn.Connect(
                _config.IpAddress, _config.Password, _config.UserName, _config.Timeout);
            if (symbolResult != 0)
            {
                SafeDisconnect(symbolConn);
                return false;
            }

            // 2. 创建连接池
            int poolSize = Math.Max(1, _config.S7CommPlusPoolSize);
            var pool = new S7CommPlusConnectionPool(poolSize);
            int poolResult = pool.Connect(
                _config.IpAddress, _config.Password, _config.UserName, _config.Timeout);
            if (poolResult != 0)
            {
                SafeDisconnect(symbolConn);
                pool.Dispose();
                return false;
            }

            _symbolConn = symbolConn;
            _pool = pool;
            _isConnected = true;
            return true;
        }, timeoutMs, () => MarkConnectionLost()).ConfigureAwait(false);
    }
    catch
    {
        MarkConnectionLost();
        return false;
    }
    finally
    {
        _connectLock.Release();
    }
}
```

#### 4.2.3 ReadBatchAsync 改造

核心变化：**去掉外层 BatchSize=100 的分块，直接将全部地址交给连接池并行处理**。

```csharp
public async Task<Dictionary<string, object?>> ReadBatchAsync(
    IEnumerable<VariableReadRequest> requests)
{
    var requestList = requests?.ToList() ?? new List<VariableReadRequest>();
    var emptyResults = CreateNullResults(requestList);

    if (requestList.Count == 0 || !IsConnected)
        return emptyResults;

    // 动态超时：基于点位数量计算
    // 每 20 个变量一次 PLC 请求 (~40ms)，除以连接池并行度，再加 2s 余量
    int poolSize = _pool?.PoolSize ?? 1;
    int estimatedRequests = (int)Math.Ceiling(requestList.Count / 20.0);
    int estimatedMs = (int)Math.Ceiling(estimatedRequests / (double)poolSize) * 50 + 2000;
    int timeoutMs = Math.Max(OperationTimeoutMs, estimatedMs);

    if (!await _readLock.WaitAsync(timeoutMs).ConfigureAwait(false))
        return emptyResults;

    try
    {
        var pool = _pool;
        if (pool == null || !pool.IsConnected)
            return emptyResults;

        return await RunWithTimeout(
            () => ReadBatchCorePooled(pool, requestList),
            timeoutMs,
            () => MarkConnectionLost()).ConfigureAwait(false);
    }
    catch
    {
        MarkConnectionLost();
        return emptyResults;
    }
    finally
    {
        _readLock.Release();
    }
}
```

#### 4.2.4 ReadBatchCorePooled — 池化批量读取

```csharp
private Dictionary<string, object?> ReadBatchCorePooled(
    S7CommPlusConnectionPool pool, List<VariableReadRequest> requestList)
{
    var results = CreateNullResults(requestList);

    // 1. 解析所有地址（使用 _symbolConn + 缓存）
    var resolvedItems = new List<(VariableReadRequest Request, ResolvedAddress Resolved)>(
        requestList.Count);

    foreach (var request in requestList)
    {
        try
        {
            resolvedItems.Add((request, ResolveAddress(_symbolConn!, request.Address)));
        }
        catch
        {
            results[request.Address] = null;
        }
    }

    if (resolvedItems.Count == 0)
        return results;

    // 2. 交给连接池并行读取（内部自动分片 + 按 TagsPerReadRequestMax 拆分）
    var addressList = resolvedItems.Select(x => x.Resolved.Address).ToList();
    int readResult = pool.ReadValues(addressList, out var values, out var errors);

    if (readResult != 0)
    {
        MarkConnectionLost();
        throw new InvalidOperationException($"S7COMM pool ReadValues failed: {readResult}");
    }

    // 3. 转换结果
    for (int i = 0; i < resolvedItems.Count; i++)
    {
        var request = resolvedItems[i].Request;
        if (i < errors.Count && errors[i] == 0 && i < values.Count && values[i] != null)
        {
            results[request.Address] = ConvertPValue(values[i], request.DataType);
        }
    }

    return results;
}
```

#### 4.2.5 WriteValueAsync 改造

写入同样通过连接池：

```csharp
private async Task WriteValueAsync(string address, object value, PlcDataType dataType)
{
    if (!IsConnected)
        throw new InvalidOperationException("S7COMM PLC is not connected.");

    int timeoutMs = Math.Max(OperationTimeoutMs, _config.Timeout);

    if (!await _writeLock.WaitAsync(timeoutMs).ConfigureAwait(false))
        throw new TimeoutException("S7COMM write lock timeout.");

    try
    {
        var pool = _pool;
        if (pool == null || !pool.IsConnected)
            throw new InvalidOperationException("S7COMM PLC is not connected.");

        await RunWithTimeout(() =>
        {
            var resolved = ResolveAddress(_symbolConn!, address);
            var writeValue = CreateWriteValue(value, dataType, resolved.Softdatatype);

            int result = pool.WriteValues(
                new List<ItemAddress> { resolved.Address },
                new List<PValue> { writeValue },
                out var errors);

            if (result != 0)
            {
                MarkConnectionLost();
                throw new InvalidOperationException(
                    $"S7COMM pool WriteValues failed: {result}");
            }

            if (errors.Count > 0 && errors[0] != 0)
                throw new InvalidOperationException(
                    $"S7COMM write item failed: {errors[0]}");

            return true;
        }, timeoutMs, () => MarkConnectionLost()).ConfigureAwait(false);
    }
    catch (Exception ex) when (ex is not ArgumentException
        && ex is not FormatException
        && ex is not InvalidCastException
        && ex is not InvalidOperationException
        && ex is not OverflowException
        && ex is not TimeoutException)
    {
        MarkConnectionLost();
        throw;
    }
    finally
    {
        _writeLock.Release();
    }
}
```

#### 4.2.6 DisconnectInternalAsync 改造

```csharp
private async Task DisconnectInternalAsync(bool clearCache)
{
    _isConnected = false;
    if (clearCache)
        _addressCache.Clear();

    var pool = Interlocked.Exchange(ref _pool, null);
    var symbolConn = Interlocked.Exchange(ref _symbolConn, null);

    if (pool == null && symbolConn == null)
        return;

    var disconnectTask = Task.Run(() =>
    {
        pool?.Dispose();
        SafeDisconnect(symbolConn);
    });

    try
    {
        await disconnectTask.WaitAsync(TimeSpan.FromMilliseconds(5000))
            .ConfigureAwait(false);
    }
    catch
    {
        // 断开超时不阻塞 UI 或重连循环
    }
}
```

#### 4.2.7 IsConnected 属性改造

```csharp
public bool IsConnected => _isConnected && _pool != null && _pool.IsConnected;
```

---

## 5. 数据模型扩展

### 5.1 PlcConnection 实体

`PlcCommunication.Models/PlcConnection.cs` 新增字段：

```csharp
/// <summary>
/// S7Comm+ 连接池大小，默认 4
/// </summary>
[SugarColumn(IsNullable = true)]
public int S7CommPlusPoolSize { get; set; } = 4;
```

### 5.2 PlcConnectionItem UI 模型

对应的 UI 绑定属性：

```csharp
private int _s7CommPlusPoolSize = 4;
public int S7CommPlusPoolSize
{
    get => _s7CommPlusPoolSize;
    set { _s7CommPlusPoolSize = value; OnPropertyChanged(); }
}
```

### 5.3 数据库迁移

SqlSugar 自动迁移，无需手动建表。新安装用户默认值为 4，老用户升级后该字段为 NULL，代码中用 `?? 4` 兜底。

---

## 6. UI 界面改动

在 `MainWindow.xaml` 的 S7COMM 协议配置区域新增：

```xml
<!-- S7COMM+ 连接池大小（仅 S7COMM 协议可见） -->
<StackPanel Orientation="Horizontal"
            Visibility="{Binding IsS7CommProtocol, Converter={StaticResource BoolToVisibility}}">
    <TextBlock Text="连接池大小:" VerticalAlignment="Center" Margin="0,0,8,0"/>
    <TextBox Text="{Binding SelectedConnection.S7CommPlusPoolSize, UpdateSourceTrigger=PropertyChanged}"
             Width="60" VerticalAlignment="Center"/>
    <TextBlock Text="(建议 S7-1200: 2~4, S7-1500: 4~8)"
               VerticalAlignment="Center" Margin="8,0,0,0"
               Foreground="Gray" FontSize="11"/>
</StackPanel>
```

---

## 7. 风险与注意事项

### 7.1 PLC 连接数限制

| PLC 型号 | 最大连接数 | 建议池大小 | 总连接数（池+符号） |
|----------|-----------|-----------|-------------------|
| S7-1200 | 8-16 | 2-4 | 3-5 |
| S7-1500 | 16-32 | 4-8 | 5-9 |
| S7-1500H（冗余） | 32-64 | 8-16 | 9-17 |

> 如果 PLC 上还有 HMI、SCADA 等其他客户端占用连接，需相应减少池大小。

### 7.2 符号解析连接独立性

`getPlcTagBySymbol()` 内部会修改连接的 Browse 缓存状态（`dbInfoList`、`typeInfoList`），不能与池连接混用。因此必须保留一个独立的 `_symbolConn` 专用于符号解析。

### 7.3 地址缓存一致性

- 连接成功后首次读取会触发符号解析（通过 `_symbolConn`），解析结果缓存到 `_addressCache`
- 断线重连时 `clearCache: false` 保留缓存，避免重新 Browse
- 仅在用户主动断开时（`DisconnectAsync`）清除缓存
- **PLC 程序下载后变量地址可能变化**，此时需要用户手动断开重连以刷新缓存

### 7.4 超时策略

改造后采用**动态超时**，计算公式：

```
estimatedRequests = ceil(变量总数 / 20)
estimatedMs = ceil(estimatedRequests / poolSize) * 50 + 2000
timeoutMs = max(8000, estimatedMs)
```

| 变量数 | 池大小 | 预估请求数 | 预估耗时 | 实际超时 |
|--------|--------|-----------|---------|---------|
| 100 | 4 | 5 | 2.1s | 8s |
| 1000 | 4 | 50 | 2.6s | 8s |
| 5000 | 4 | 250 | 5.1s | 8s |
| 5000 | 8 | 250 | 3.6s | 8s |
| 10000 | 4 | 500 | 8.3s | 8.3s |
| 10000 | 8 | 500 | 5.1s | 8s |

### 7.5 向后兼容

- `IPlcClient` 接口不变，上层调用方（`MainViewModel`、`ForwardDataLoopAsync`）无需修改
- `S7CommPlusPoolSize` 默认值 4，老数据库升级后自动兼容
- 若用户设置 `S7CommPlusPoolSize = 1`，行为退化为接近当前的单连接模式

---

## 8. 测试计划

### 8.1 功能测试

| 测试项 | 验证内容 | 预期结果 |
|--------|---------|---------|
| 连接建立 | 池大小 1/4/8 分别连接 S7-1500 | 所有连接成功，日志输出连接数 |
| 100 点读取 | 与改造前结果对比 | 值完全一致 |
| 5000 点读取 | 一次 ReadBatchAsync | 全部成功返回，耗时 < 3s |
| 混合读写 | 读取 5000 点同时写入 10 点 | 互不阻塞，均成功 |
| 断线重连 | 拔网线后恢复 | 自动重连，地址缓存保留 |
| 超时处理 | PLC 离线时调用读取 | 超时后返回空，不卡死 UI |

### 8.2 压力测试

| 测试项 | 参数 | 验收标准 |
|--------|------|---------|
| 持续采集 | 5000 点，1s 周期，持续 1 小时 | 无内存泄漏，无连接断开 |
| 极限点位 | 10000 点，4 连接池 | 采集周期 < 10s |
| 并发写入 | 读取 5000 点同时批量写入 100 点 | 读写均成功 |

---

## 9. 实施步骤

```
Step 1  PlcConnection.cs 新增 S7CommPlusPoolSize 字段
   │
Step 2  S7CommPlusClient.cs 核心改造
   │    ├── 替换字段（_pool + _symbolConn）
   │    ├── 改造 ConnectAsync
   │    ├── 改造 ReadBatchAsync + ReadBatchCorePooled
   │    ├── 改造 WriteValueAsync
   │    ├── 改造 DisconnectInternalAsync
   │    └── 改造 IsConnected
   │
Step 3  MainWindow.xaml 添加连接池大小配置 UI
   │
Step 4  MainViewModel.cs 传递 S7CommPlusPoolSize 到 PlcConnectionConfig
   │
Step 5  编译验证（dotnet build）
   │
Step 6  连接实际 PLC 测试
```

预计改动 4 个文件，核心改动集中在 `S7CommPlusClient.cs`。
