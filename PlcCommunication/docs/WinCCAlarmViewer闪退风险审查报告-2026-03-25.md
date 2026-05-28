# WinCCAlarmViewer 闪退风险审查报告

审查日期：2026-03-25

审查对象：
- `WinCCAlarmViewer`

审查目标：
- 重点检查程序在运行过程中是否仍存在“闪退、退进程、无提示退出、后台线程异常导致进程终止”的风险

审查方式：
- 静态代码审阅
- 关键异常链路检查
- COM 调用与线程模型检查
- 启停/清理路径检查
- 项目编译验证

执行记录：
- `dotnet build WinCCAlarmViewer\WinCCAlarmViewer.csproj -c Debug`
- 重点审阅文件：
  - `WinCCAlarmViewer/App.xaml.cs`
  - `WinCCAlarmViewer/MainWindow.xaml.cs`
  - `WinCCAlarmViewer/ComWorker.cs`
  - `WinCCAlarmViewer/ComWorkerPool.cs`
  - `WinCCAlarmViewer/WinccCollectionService.cs`
  - `WinCCAlarmViewer/TcpForwardServer.cs`
  - `WinCCAlarmViewer/WinCCRuntimeHelper.cs`
  - `WinCCAlarmViewer/WinccComClient.cs`
  - `WinCCAlarmViewer/SettingsStore.cs`

## 一、总体结论

当前 `WinCCAlarmViewer` 可以成功编译，且表面上已经补充了一部分异常兜底逻辑，但从运行期稳定性角度看，仍然不能判定为“已经没有闪退风险”。

本次审查确认仍存在 5 项需要处理的问题，其中：
- 高风险问题：3 项
- 中风险问题：2 项

这些问题主要集中在以下几类场景：
- WinCC COM 调用卡死或异常返回后的清理
- WinCC Runtime 未启动或正在退出时的原生 COM 调用
- 启动阶段使用线程池线程直接访问 WinCC COM
- 启动期本地配置库异常
- TCP 客户端异常报文导致内存持续增长

结论摘要：
- 编译结果：成功
- 编译警告：0
- 编译错误：0
- 真实 WinCC 现场回归：本次未执行

## 二、详细问题清单

### 1. 高风险：`ComWorker` 关闭超时后仍释放同步句柄，后台线程恢复后可能直接打崩进程

严重级别：高

问题描述：
`ComWorker.Dispose()` 在通知线程退出后，只等待最多 5 秒就会继续释放 `_workEvent` 和 `_doneEvent`。如果工作线程当时卡在某个 COM 调用里，没有在 5 秒内真正退出，那么它稍后一旦继续执行到 `finally` 里的 `_doneEvent.Set()`，就会访问已经释放的同步对象。

涉及位置：
- `WinCCAlarmViewer/ComWorker.cs:91`
- `WinCCAlarmViewer/ComWorker.cs:98`
- `WinCCAlarmViewer/ComWorker.cs:324`
- `WinCCAlarmViewer/ComWorker.cs:367`
- `WinCCAlarmViewer/App.xaml.cs:129`

影响：
- 停止转发服务时可能直接退进程
- 退出应用时可能在后台线程抛出未处理异常
- WinCC COM 调用卡顿、无响应、阻塞返回较慢时，触发概率会上升

风险判断依据：
- 当前代码没有在 `Join(5000)` 超时后区分“线程已退出”和“线程仍存活”
- `AppDomain.CurrentDomain.UnhandledException` 只能记录严重异常，不能阻止后台线程未处理异常导致进程退出

建议修复：
- 只有在线程确认退出后再释放 `_workEvent` 和 `_doneEvent`
- 若 `Join` 超时，应记录日志并避免继续释放线程仍可能访问的对象
- 对 `WorkerLoop` 退出链路增加更稳妥的终止策略，避免 COM 卡死时走到“对象先释放、线程后收尾”的状态

---

### 2. 高风险：实际运行链路仍存在“未预检直接访问 WinCC COM”的原生崩溃面

严重级别：高

问题描述：
程序当前真正用于转发采集的连接链路是 `WinccCollectionService -> ComWorkerPool -> ComWorker.DoConnect()`。这条路径里，`ComWorker` 会直接执行：

- `Type.GetTypeFromProgID("CCHMIRUNTIME.HMIRuntime")`
- `Activator.CreateInstance(...)`
- 读取 `Tags`
- 读取 `Connect`

但这里没有先做 WinCC Runtime 进程存在性预检。项目中的另一份实现 `WinccComClient.IsWinccRuntimeRunning()` 已明确把“未预检直接 COM 调用可能触发 `AccessViolationException`”当作已知风险处理，说明这个风险在当前项目背景下并不是理论问题。

涉及位置：
- `WinCCAlarmViewer/ComWorker.cs:104`
- `WinCCAlarmViewer/ComWorker.cs:120`
- `WinCCAlarmViewer/WinccCollectionService.cs:96`
- `WinCCAlarmViewer/WinccComClient.cs:37`
- `WinCCAlarmViewer/WinccComClient.cs:76`

影响：
- WinCC Runtime 未启动时，转发服务的首次连接可能不是“失败后重试”，而是直接触发进程级崩溃
- WinCC Runtime 正在关闭、重启或状态不稳定时，重连过程存在原生异常风险
- 这类异常可能绕过普通 `try/catch`

建议修复：
- 在 `ComWorker.DoConnect()` 前统一复用 `IsWinccRuntimeRunning()` 这一类进程预检逻辑
- 将 WinCC COM 访问路径统一收口，不要让不同实现分别维护不同的安全边界
- 对“WinCC 未启动”“WinCC 正在退出”“Connect 标签不存在”三种场景分别做快速失败处理

---

### 3. 高风险：启动阶段通过 `Task.Run` 在非 STA 线程直接读取 WinCC COM，仍有闪退可能

严重级别：高

问题描述：
主窗口加载时会自动读取 `@DatasourceNameRT`，调用路径如下：

- `MainWindow_Loaded`
- `AutoReadDatasourceName`
- `Task.Run(() => WinCCRuntimeHelper.ReadDatasourceName())`

而 `WinCCRuntimeHelper.ReadDatasourceName()` 内部是直接创建 HMIRuntime COM 对象并读取 Tag。这里没有复用 `ComWorker` 的 STA 线程模型，而是把 COM 调用交给线程池线程执行。线程池线程通常是 MTA，和 WinCC COM 的线程模型并不一致。

涉及位置：
- `WinCCAlarmViewer/MainWindow.xaml.cs:41`
- `WinCCAlarmViewer/MainWindow.xaml.cs:52`
- `WinCCAlarmViewer/WinCCRuntimeHelper.cs:19`
- `WinCCAlarmViewer/ComWorker.cs:58`

影响：
- 程序启动时就可能在自动读取数据库名这一步出现原生 COM 异常
- 点击“刷新数据库名”时也可能再次触发相同风险
- 即使异常未表现为闪退，也可能导致启动阶段不稳定、卡死或异常退出

建议修复：
- 将 `ReadDatasourceName()` 迁移到与 `ComWorker` 相同的 STA 访问模型中
- 不要直接用 `Task.Run` 承载 WinCC COM 调用
- 读取前先做 WinCC Runtime 存活预检，并增加明确的超时控制

---

### 4. 中风险：`SettingsStore` 在窗口字段初始化阶段就访问 SQLite，异常可能直接打断启动

严重级别：中

问题描述：
`MainWindow` 的 `_settings` 字段在构造函数执行前就会调用 `new SettingsStore()`，而 `SettingsStore` 构造函数内部会立刻创建或打开 `settings.db` 并执行建表语句。这个过程如果遇到数据库损坏、文件被占用、目录权限不足等情况，异常发生点会早于 `LoadAllSettings()` 中的 `try/catch`。

涉及位置：
- `WinCCAlarmViewer/MainWindow.xaml.cs:19`
- `WinCCAlarmViewer/MainWindow.xaml.cs:25`
- `WinCCAlarmViewer/SettingsStore.cs:12`
- `WinCCAlarmViewer/SettingsStore.cs:21`

影响：
- 程序启动阶段可能直接失败
- 某些机器上会表现为启动即退、窗口来不及稳定显示
- 当前错误提示链路不够靠前，定位成本较高

建议修复：
- 将 `SettingsStore` 的初始化放到可控的 `try/catch` 范围内
- 对 `settings.db` 异常增加降级策略，例如临时回退到默认配置
- 启动失败时输出更明确的错误信息，避免仅表现为应用直接退出

---

### 5. 中风险：TCP 收包缓冲无上限，异常客户端可通过超长消息拖垮进程

严重级别：中

问题描述：
`MonitorClientAsync()` 使用 `StringBuilder` 累积客户端发来的数据，只有遇到换行符才会切分消息并处理。如果客户端持续发送不带换行的大报文，`dataBuffer` 会无限增长，当前实现没有上限保护，也没有在消息超长时断开客户端。

涉及位置：
- `WinCCAlarmViewer/TcpForwardServer.cs:207`
- `WinCCAlarmViewer/TcpForwardServer.cs:220`
- `WinCCAlarmViewer/TcpForwardServer.cs:224`
- `WinCCAlarmViewer/TcpForwardServer.cs:235`

影响：
- 长连接异常或恶意客户端可持续占用内存
- 运行时间长后可能触发高内存占用，严重时导致 `OutOfMemoryException`
- 一旦触发内存级故障，应用有概率直接退出

建议修复：
- 为单条消息和单连接缓冲区增加最大长度限制
- 超限后立即断开该客户端并记录日志
- 对 JSON 解析入口增加基础协议防护，避免把无上限字符串直接积压在内存里

## 三、编译与验证结果

### 1. 编译结果

执行命令：

```powershell
dotnet build WinCCAlarmViewer\WinCCAlarmViewer.csproj -c Debug
```

结果：
- 构建成功
- 0 个错误
- 0 个警告

说明：
- 当前项目在“能否通过编译”这个维度上是健康的
- 但编译通过并不等于运行期稳定，尤其无法覆盖 WinCC COM 原生异常、线程退出竞态和异常报文压力

### 2. 本次验证边界

本次结论主要基于：
- 代码静态审查
- 启停链路分析
- 编译验证

本次未执行：
- 实机 WinCC Runtime 联调
- WinCC Runtime 运行中重启/关闭场景验证
- COM 调用卡死场景验证
- 恶意 TCP 客户端压力测试

因此本报告对 WinCC COM 原生崩溃风险采取保守结论，即：只要代码路径仍保留这类未受控访问，就视为“仍存在闪退风险”。

## 四、修复优先级建议

建议按以下顺序处理：

1. 先修复 `ComWorker.Dispose()` 的线程退出与同步对象释放竞态
2. 统一收口 WinCC COM 连接前的 Runtime 预检逻辑
3. 把启动阶段 `ReadDatasourceName()` 改到受控的 STA 线程模型
4. 为 `SettingsStore` 初始化增加受控降级和明确错误提示
5. 为 TCP 收包链路增加消息大小和缓冲区上限

## 五、审查结论

结论是：`WinCCAlarmViewer` 当前还不能判定为“运行过程中已经没有闪退风险”。

其中前 3 项属于优先级较高的问题：
- 一项是明确的线程清理竞态
- 两项是 WinCC COM 原生访问路径仍不够安全

如果这些问题不处理，程序在以下场景下仍可能出现直接退进程：
- 启动时 WinCC Runtime 不可用
- 运行中 WinCC Runtime 重启或退出
- 停止转发服务或退出程序时，COM 工作线程尚未完全收尾

如果需要，下一步可以继续输出：
- 修复方案清单
- 逐项补丁
- 回归测试清单
- 修复后的复审报告
