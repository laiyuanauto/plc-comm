# WinCC 数据采集转发系统 — 部署指南

## 1. 系统架构

```
WinCC 工控机                                    管理端 / 办公电脑
┌────────────────────────┐                    ┌────────────────────────┐
│  WinCC Runtime         │                    │  PlcCommunication.App  │
│  (必须正在运行)          │                    │  (WPF 主程序)           │
│                        │    TCP 8890        │                        │
│  WinccForwarder.exe   ─┼───────────────────►│  WinCC 管理 Tab         │
│  (采集转发服务)          │    JSON 数据        │  (接收数据 / 写入变量)   │
│                        │                    │                        │
└────────────────────────┘                    └────────────────────────┘
```

| 组件 | 部署位置 | 作用 |
|------|---------|------|
| **WinccForwarder.exe** | WinCC 工控机 | 通过 COM 读取 WinCC 变量，TCP 转发给客户端 |
| **PlcCommunication.App** | 任意 Windows 电脑 | 接收 WinCC 数据、显示实时值、远程写入变量 |

---

## 2. 环境要求

### WinCC 工控机（运行 WinccForwarder）

| 项目 | 要求 |
|------|------|
| 操作系统 | Windows 10 / 11 / Server 2016+ |
| WinCC 版本 | WinCC V7.x / V8.x（需安装 Runtime） |
| .NET Runtime | 无需安装（已打包为独立运行） |
| 网络 | 开放 TCP 端口 8890（可自定义） |

### 管理端电脑（运行 PlcCommunication.App）

| 项目 | 要求 |
|------|------|
| 操作系统 | Windows 10 / 11 |
| .NET Runtime | .NET 8.0 Desktop Runtime（如使用依赖框架版本） |
| 网络 | 能访问 WinCC 工控机的 TCP 8890 端口 |

---

## 3. WinCC 工控机端部署

### 3.1 前置准备：WinCC 项目配置

在 WinCC 项目中**必须创建一个名为 `Connect` 的内部变量**，用于验证 Runtime 连接状态。

步骤：
1. 打开 WinCC Explorer
2. 展开「变量管理」→「内部变量」
3. 右键 →「新建变量」
4. 变量名设为 **`Connect`**
5. 数据类型选择「二进制变量」（Bit）或任意类型均可（仅用于验证连接）
6. 保存并激活项目

### 3.2 部署文件

将以下文件复制到 WinCC 工控机的任意目录（例如 `D:\WinccForwarder\`）：

```
D:\WinccForwarder\
├── WinccForwarder.exe      ← 主程序（约 65MB，独立运行）
└── appsettings.json         ← 配置文件（必须与 exe 同目录）
```

### 3.3 配置文件说明

编辑 `appsettings.json`：

```json
{
  "WinccForwarder": {
    "TcpPort": 8890,
    "CollectionIntervalMs": 3000,
    "Tags": [
      {
        "Name": "Connect",
        "DataType": "Bit",
        "Remark": "连接测试变量"
      },
      {
        "Name": "温度_PV",
        "DataType": "Real",
        "Remark": "温度过程值"
      },
      {
        "Name": "压力_PV",
        "DataType": "Real",
        "Remark": "压力过程值"
      },
      {
        "Name": "阀门开度",
        "DataType": "Int",
        "Remark": "阀门开度百分比"
      }
    ]
  }
}
```

| 配置项 | 默认值 | 说明 |
|--------|--------|------|
| `TcpPort` | 8890 | TCP 监听端口，客户端通过此端口连接 |
| `CollectionIntervalMs` | 3000 | 采集间隔（毫秒），即每隔多久读取一次 WinCC 变量 |
| `Tags` | — | 需要采集的 WinCC 变量列表 |
| `Tags[].Name` | — | **变量名，必须与 WinCC 中完全一致**（区分大小写） |
| `Tags[].DataType` | — | 数据类型：`Bit`, `Byte`, `Word`, `DWord`, `Int`, `DInt`, `Real`, `String` |
| `Tags[].Remark` | — | 备注说明（可选） |

> **注意：** `Tags` 中的变量名必须与 WinCC 项目中的变量名完全一致。也可以不在配置文件中预设变量，而是通过 PlcCommunication.App 动态同步变量列表。

### 3.4 启动服务

WinccForwarder 支持两种运行模式：

#### 模式一：直接运行（调试用）

1. 确保 **WinCC Runtime 已激活运行**
2. 双击 `WinccForwarder.exe`，会以控制台窗口方式运行
3. 按 `Ctrl+C` 可优雅退出

正常启动后控制台输出：

```
info: WinccForwarder.WinccCollectionService[0]
      ==========================================
info: WinccForwarder.WinccCollectionService[0]
          WinCC 数据转发服务 (WinccForwarder)
info: WinccForwarder.WinccCollectionService[0]
      TCP 端口: 8890
info: WinccForwarder.WinccCollectionService[0]
      [TCP] TCP 服务已启动，监听端口: 8890
info: WinccForwarder.WinccCollectionService[0]
      [WinCC] 已连接到 WinCC Runtime
```

#### 模式二：Windows 服务（推荐，后台运行 + 开机自启）

以**管理员身份**运行 PowerShell，执行以下命令：

```powershell
# 安装服务（注意修改路径为实际 exe 所在位置）
sc.exe create WinccForwarder binPath="D:\WinccForwarder\WinccForwarder.exe" start=auto
sc.exe description WinccForwarder "WinCC 数据采集转发服务"

# 启动服务
sc.exe start WinccForwarder
```

安装后可在「服务」管理器（`services.msc`）中查看和管理。

**卸载服务：**

```powershell
sc.exe stop WinccForwarder
sc.exe delete WinccForwarder
```

> **注意：** 作为 Windows 服务运行时，日志会写入 Windows 事件查看器（Event Viewer → 应用程序日志），可通过搜索来源 `WinccForwarder` 查看。

### 3.5 防火墙配置

如果客户端从其他电脑连接，需要开放 TCP 端口：

```powershell
# 以管理员身份运行 PowerShell
netsh advfirewall firewall add rule name="WinccForwarder" dir=in action=allow protocol=TCP localport=8890
```

---

## 4. 管理端部署

### 4.1 部署文件

将 PlcCommunication.App 发布目录复制到管理端电脑。

发布命令（在开发机上执行）：

```bash
# 独立运行版本（无需安装 .NET Runtime，推荐）
dotnet publish PlcCommunication.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o "./publish/App"

# 依赖框架版本（需目标机器安装 .NET 8.0 Desktop Runtime）
dotnet publish PlcCommunication.App -c Release -r win-x64 --self-contained false -o "./publish/App"
```

### 4.2 连接 WinCC 转发服务

1. 启动 `PlcCommunication.App.exe`
2. 在左侧抽屉中选择一个**项目**（如果没有先创建一个）
3. 切换到顶部 **「WinCC 管理」** 标签页
4. 展开「添加 WinCC 设备」面板：

| 字段 | 填写内容 |
|------|---------|
| 设备名称 | 自定义名称，例如 `WinCC-生产线1` |
| 转发端地址 | WinCC 工控机的 IP 地址，例如 `192.168.1.100` |
| 端口 | `8890`（与 WinccForwarder 配置一致） |

5. 点击 **「添加设备」**
6. 在设备列表中选中刚添加的设备，点击 **「启用」**
7. 底部状态栏的 WinCC 状态变为绿色 **「已连接」**

### 4.3 添加 WinCC 变量

**手动添加：**

1. 在「WinCC 变量管理」区域输入变量名、数据类型、备注
2. 变量名必须与 WinCC 项目中的变量名完全一致
3. 点击「添加变量」
4. 变量列表会自动同步到 WinccForwarder，开始接收实时数据

**Excel 批量导入：**

1. 准备 Excel 文件（.xlsx 格式），表头如下：

| 变量名 | 数据类型 | 备注 |
|--------|---------|------|
| 温度_PV | Real | 温度过程值 |
| 压力_PV | Real | 压力过程值 |
| 阀门开度 | Int | 阀门开度百分比 |

2. 点击「导入」按钮，选择 Excel 文件
3. 导入完成后自动同步到转发端

### 4.4 写入 WinCC 变量

1. 在变量列表中双击「当前值」列，输入要写入的值
2. 点击 **「写入」**（写入选中变量）或 **「全部写入」**（写入所有已修改变量）
3. 底部状态栏会显示写入结果

---

## 5. 通讯协议说明

WinccForwarder 与 PlcCommunication.App 之间使用 **行分隔 JSON over TCP** 协议，如需第三方系统对接，协议格式如下：

### 5.1 数据推送（服务端 → 客户端）

```json
{"type":"variables","timestamp":"2026-02-16T10:00:00","variables":[{"name":"温度_PV","dataType":"Real","value":25.5,"remark":"温度过程值"},{"name":"压力_PV","dataType":"Real","value":1.2,"remark":"压力过程值"}]}
```

### 5.2 写入请求（客户端 → 服务端）

```json
{"type":"write","requestId":"uuid-xxx","tagName":"温度_SP","value":30.0}
```

### 5.3 写入结果（服务端 → 客户端）

```json
{"type":"writeResult","requestId":"uuid-xxx","success":true,"message":"写入成功: 温度_SP = 30.0"}
```

### 5.4 变量列表同步（客户端 → 服务端）

```json
{"type":"syncTags","tags":[{"name":"温度_PV","dataType":"Real","remark":"温度"},{"name":"压力_PV","dataType":"Real","remark":"压力"}]}
```

> 所有消息以 `\n` 换行符结尾。

---

## 6. 故障排查

| 现象 | 可能原因 | 解决方法 |
|------|---------|---------|
| WinccForwarder 显示「未找到 COM 组件」 | 未安装 WinCC 或版本不支持 | 确认 WinCC V7.x/V8.x 已安装 |
| 显示「Runtime 未运行或缺少 Connect 变量」 | WinCC Runtime 未激活 | 在 WinCC Explorer 中激活 Runtime |
| 管理端连接失败 | 网络不通或防火墙拦截 | `ping` 测试 + 检查防火墙 8890 端口 |
| 管理端连接后无数据 | 变量名不匹配 | 检查变量名是否与 WinCC 中完全一致（区分大小写） |
| 显示 `AccessViolationException` | COM 对象异常 | 程序会自动重建连接，等待 5 秒即可恢复 |
| 采集数据延迟大 | 采集间隔设置过大 | 修改 `appsettings.json` 中 `CollectionIntervalMs` |

---

## 7. 文件清单

### WinCC 工控机

```
D:\WinccForwarder\
├── WinccForwarder.exe      (65MB, 主程序)
└── appsettings.json         (配置文件)
```

### 管理端

```
D:\PlcCommunication\
├── PlcCommunication.App.exe (主程序)
├── PlcCommunication.Core.dll
├── PlcCommunication.Models.dll
├── PlcCommunication.db      (SQLite 数据库，首次运行自动创建)
└── ... (其他依赖 DLL)
```
