# PlcCommunication 接口测试文档（Postman）

## 目录

- [概述](#概述)
- [环境配置](#环境配置)
- [一、RBAC 权限管理 API（HTTP REST）](#一rbac-权限管理-apihttp-rest)
- [二、WebSocket 数据转发服务](#二websocket-数据转发服务)
- [三、TCP 数据转发服务](#三tcp-数据转发服务)
- [四、MQTT 数据转发服务](#四mqtt-数据转发服务)

---

## 概述

| 服务 | 协议 | 端口 | 认证方式 | 数据格式 |
|------|------|------|----------|----------|
| RBAC API | HTTP/REST | 8890 | X-Api-Key Header | JSON |
| WebSocket 转发 | WebSocket | 8889 | 可选（用户名+ApiKey） | JSON |
| TCP 转发 | TCP | 8888 | 可选（用户名+ApiKey） | JSON（换行分隔） |
| MQTT 转发 | MQTT | 1883 | 可选（用户名+密码） | JSON |

---

## 环境配置

### Postman 环境变量

| 变量名 | 默认值 | 说明 |
|--------|--------|------|
| `base_url` | `http://localhost:8890` | RBAC API 基础地址 |
| `ws_url` | `ws://localhost:8889/ws/` | WebSocket 连接地址 |
| `tcp_host` | `localhost` | TCP 服务地址 |
| `tcp_port` | `8888` | TCP 服务端口 |
| `mqtt_host` | `localhost` | MQTT Broker 地址 |
| `mqtt_port` | `1883` | MQTT Broker 端口 |
| `api_key` | _(从系统获取)_ | API Key |

### 公共请求头（HTTP API）

```
Content-Type: application/json
X-Api-Key: {{api_key}}
```

> **注意**: 本地请求（127.0.0.1 / ::1）可以跳过 `X-Api-Key` 认证。

### 通用错误响应格式

```json
{
  "success": false,
  "message": "错误描述信息"
}
```

### HTTP 状态码

| 状态码 | 含义 |
|--------|------|
| 200 | 请求成功 |
| 201 | 创建成功 |
| 400 | 请求参数错误 |
| 401 | 未认证（缺少或无效 API Key） |
| 403 | 权限不足 |
| 404 | 资源或接口不存在 |
| 500 | 服务器内部错误 |

---

## 一、RBAC 权限管理 API（HTTP REST）

基础地址：`http://localhost:8890/api/`

---

### 1.1 权限验证

#### `POST /api/auth/check-permission`

验证用户是否拥有指定权限。

**请求头：**
```
X-Api-Key: {{api_key}}    （本地请求可省略）
Content-Type: application/json
```

**请求体：**
```json
{
  "externalUserId": "user123",
  "permissionCode": "plc:read",
  "resourceType": "station",
  "resourceId": "station_001"
}
```

| 字段 | 类型 | 必填 | 说明 |
|------|------|------|------|
| externalUserId | string | 是 | 外部用户 ID |
| permissionCode | string | 是 | 权限代码（如 `plc:read`, `plc:write`） |
| resourceType | string | 否 | 资源类型（如 `station`） |
| resourceId | string | 否 | 资源 ID |

**成功响应（200）：**
```json
{
  "success": true,
  "allowed": true,
  "userId": 1,
  "userName": "john_doe",
  "roles": ["Administrator"],
  "message": "权限验证通过"
}
```

**失败响应（403）：**
```json
{
  "success": true,
  "allowed": false,
  "userId": 1,
  "userName": "john_doe",
  "roles": ["Viewer"],
  "message": "权限不足"
}
```

---

### 1.2 用户管理

#### `GET /api/users`

获取所有用户列表。

**请求头：**
```
X-Api-Key: {{api_key}}
```

**成功响应（200）：**
```json
{
  "success": true,
  "data": [
    {
      "id": 1,
      "externalUserId": "user123",
      "userName": "admin",
      "isActive": true,
      "roles": [
        { "id": 1, "roleName": "Administrator" }
      ]
    },
    {
      "id": 2,
      "externalUserId": "user456",
      "userName": "operator1",
      "isActive": true,
      "roles": [
        { "id": 2, "roleName": "Operator" }
      ]
    }
  ]
}
```

---

#### `POST /api/users`

创建或更新用户。

**请求头：**
```
X-Api-Key: {{api_key}}
Content-Type: application/json
```

**请求体：**
```json
{
  "externalUserId": "user789",
  "userName": "new_operator",
  "isActive": true
}
```

| 字段 | 类型 | 必填 | 说明 |
|------|------|------|------|
| externalUserId | string | 是 | 外部用户 ID（唯一标识） |
| userName | string | 是 | 用户名 |
| isActive | bool | 否 | 是否启用（默认 true） |

**成功响应（200）：**
```json
{
  "success": true,
  "data": {
    "id": 3,
    "externalUserId": "user789",
    "userName": "new_operator",
    "isActive": true
  }
}
```

---

#### `POST /api/users/{userId}/roles`

为用户分配角色。

**路径参数：**
| 参数 | 类型 | 说明 |
|------|------|------|
| userId | int | 用户 ID |

**请求体：**
```json
{
  "roleIds": [1, 2]
}
```

**成功响应（200）：**
```json
{
  "success": true,
  "message": "用户角色已更新"
}
```

---

### 1.3 角色管理

#### `GET /api/roles`

获取所有角色列表（含权限信息）。

**成功响应（200）：**
```json
{
  "success": true,
  "data": [
    {
      "id": 1,
      "roleName": "Administrator",
      "description": "系统管理员",
      "permissions": [
        { "id": 1, "permissionCode": "plc:read", "permissionName": "读取 PLC 数据" },
        { "id": 2, "permissionCode": "plc:write", "permissionName": "写入 PLC 数据" }
      ]
    },
    {
      "id": 2,
      "roleName": "Operator",
      "description": "操作员",
      "permissions": [
        { "id": 1, "permissionCode": "plc:read", "permissionName": "读取 PLC 数据" }
      ]
    }
  ]
}
```

---

#### `POST /api/roles`

创建新角色。

**请求体：**
```json
{
  "roleName": "Engineer",
  "description": "工程师角色"
}
```

**成功响应（201）：**
```json
{
  "success": true,
  "data": {
    "id": 3,
    "roleName": "Engineer",
    "description": "工程师角色"
  }
}
```

---

#### `PUT /api/roles/{roleId}/permissions`

设置角色的权限列表。

**路径参数：**
| 参数 | 类型 | 说明 |
|------|------|------|
| roleId | int | 角色 ID |

**请求体：**
```json
{
  "permissionIds": [1, 2, 3]
}
```

**成功响应（200）：**
```json
{
  "success": true,
  "message": "角色权限已更新"
}
```

---

### 1.4 权限管理

#### `GET /api/permissions`

获取所有权限定义。

**成功响应（200）：**
```json
{
  "success": true,
  "data": [
    {
      "id": 1,
      "permissionCode": "plc:read",
      "permissionName": "读取 PLC 数据",
      "resourceType": "plc"
    },
    {
      "id": 2,
      "permissionCode": "plc:write",
      "permissionName": "写入 PLC 数据",
      "resourceType": "plc"
    }
  ]
}
```

---

### 1.5 资源授权管理

#### `GET /api/authorizations/{roleId}`

获取指定角色的资源授权列表。

**路径参数：**
| 参数 | 类型 | 说明 |
|------|------|------|
| roleId | int | 角色 ID |

**成功响应（200）：**
```json
{
  "success": true,
  "data": [
    {
      "id": 1,
      "roleId": 1,
      "resourceType": "station",
      "resourceId": "PLC1"
    }
  ]
}
```

---

#### `POST /api/authorizations`

创建资源授权。

**请求体：**
```json
{
  "roleId": 1,
  "resourceType": "station",
  "resourceId": "PLC1"
}
```

| 字段 | 类型 | 必填 | 说明 |
|------|------|------|------|
| roleId | int | 是 | 角色 ID |
| resourceType | string | 是 | 资源类型（如 `station`） |
| resourceId | string | 是 | 资源 ID（如站点名称） |

**成功响应（201）：**
```json
{
  "success": true,
  "data": {
    "id": 1
  }
}
```

---

#### `DELETE /api/authorizations/{authId}`

删除资源授权。

**路径参数：**
| 参数 | 类型 | 说明 |
|------|------|------|
| authId | int | 授权记录 ID |

**成功响应（200）：**
```json
{
  "success": true,
  "message": "授权已删除"
}
```

---

### 1.6 API Key 管理

#### `GET /api/keys`

获取所有 API Key 列表。

**成功响应（200）：**
```json
{
  "success": true,
  "data": [
    {
      "id": 1,
      "apiKey": "a1b2c3d4-e5f6-7890-abcd-ef1234567890",
      "keyName": "集成接口密钥",
      "userId": 1,
      "isActive": true,
      "expiresAt": "2025-12-31T23:59:59"
    }
  ]
}
```

---

#### `POST /api/keys`

创建新的 API Key。

**请求体：**
```json
{
  "keyName": "第三方系统密钥",
  "userId": 1,
  "expiresAt": "2025-12-31T23:59:59"
}
```

| 字段 | 类型 | 必填 | 说明 |
|------|------|------|------|
| keyName | string | 是 | 密钥名称 |
| userId | int | 是 | 关联用户 ID |
| expiresAt | string | 否 | 过期时间（ISO 格式） |

**成功响应（201）：**
```json
{
  "success": true,
  "data": {
    "id": 2,
    "apiKey": "generated-uuid-key-here",
    "keyName": "第三方系统密钥"
  }
}
```

---

#### `PUT /api/keys/{keyId}`

启用/禁用 API Key。

**路径参数：**
| 参数 | 类型 | 说明 |
|------|------|------|
| keyId | int | API Key ID |

**请求体：**
```json
{
  "isActive": false
}
```

**成功响应（200）：**
```json
{
  "success": true,
  "message": "API Key 已禁用"
}
```

---

#### `DELETE /api/keys/{keyId}`

删除 API Key。

**成功响应（200）：**
```json
{
  "success": true,
  "message": "API Key 已删除"
}
```

---

### 1.7 操作日志

#### `GET /api/logs`

查询操作日志。

**查询参数：**
| 参数 | 类型 | 必填 | 说明 |
|------|------|------|------|
| startTime | string | 否 | 开始时间（ISO 格式） |
| endTime | string | 否 | 结束时间（ISO 格式） |
| userId | int | 否 | 用户 ID 过滤 |
| page | int | 否 | 页码（默认 1） |
| pageSize | int | 否 | 每页条数（默认 50） |

**示例请求：**
```
GET /api/logs?startTime=2024-01-01&endTime=2024-12-31&page=1&pageSize=20
```

**成功响应（200）：**
```json
{
  "success": true,
  "data": [
    {
      "id": 1,
      "userId": 1,
      "userName": "admin",
      "operationType": "create",
      "resourceType": "role",
      "resourceId": "1",
      "description": "创建角色: Administrator",
      "isSuccess": true,
      "failReason": null,
      "clientIp": "192.168.1.100",
      "createTime": "2024-01-15 10:30:45"
    }
  ],
  "total": 100,
  "page": 1,
  "pageSize": 20
}
```

---

### 1.8 远程写入日志

#### `GET /api/writeLogs`

查询远程写入日志。

**查询参数：**
| 参数 | 类型 | 必填 | 说明 |
|------|------|------|------|
| startTime | string | 否 | 开始时间 |
| endTime | string | 否 | 结束时间 |
| source | string | 否 | 来源过滤（`TCP` / `WebSocket` / `MQTT`） |
| stationName | string | 否 | 站点名称过滤 |
| isSuccess | bool | 否 | 是否成功过滤 |
| page | int | 否 | 页码（默认 1） |
| pageSize | int | 否 | 每页条数（默认 50） |

**示例请求：**
```
GET /api/writeLogs?source=WebSocket&stationName=PLC1&isSuccess=true&page=1&pageSize=20
```

**成功响应（200）：**
```json
{
  "success": true,
  "data": [
    {
      "id": 1,
      "source": "WebSocket",
      "clientId": "192.168.1.100:12345",
      "stationName": "PLC1",
      "variableName": "温度设定值",
      "dataType": "Real",
      "writeValue": "25.5",
      "isSuccess": true,
      "resultMessage": "写入成功",
      "requestId": "uuid-12345",
      "createTime": "2024-01-15 10:30:45"
    }
  ],
  "total": 50,
  "page": 1,
  "pageSize": 20
}
```

---

### 1.9 MQTT Broker 认证（内部接口）

> 以下接口供 MQTT Broker 调用，**不需要** `X-Api-Key` 认证。

#### `POST /api/mqtt/auth`

MQTT 客户端连接认证。

**请求体：**
```json
{
  "username": "user123",
  "password": "api_key_here",
  "clientid": "mqtt_client_001",
  "peerhost": "192.168.1.100"
}
```

**成功响应（200 - 允许）：**
```json
{
  "result": "allow",
  "is_superuser": true
}
```

**失败响应（200 - 拒绝）：**
```json
{
  "result": "deny"
}
```

---

#### `POST /api/mqtt/acl`

MQTT 客户端 ACL（访问控制）检查。

**请求体：**
```json
{
  "username": "user123",
  "topic": "plc/项目A/PLC1/data",
  "action": "subscribe",
  "qos": 0
}
```

| 字段 | 类型 | 说明 |
|------|------|------|
| username | string | MQTT 用户名 |
| topic | string | 请求的 Topic |
| action | string | 操作类型：`subscribe` 或 `publish` |
| qos | int | QoS 等级 |

**ACL 规则：**

| 操作 | Topic 模式 | 所需权限 |
|------|-----------|----------|
| subscribe | `plc/+/+/data` | `plc:read` |
| subscribe | `plc/+/+/writeResult` | `plc:read` |
| subscribe | `plc/operatorMessages` | `plc:read` |
| publish | `plc/+/+/write` | `plc:write` |

**成功响应（200）：**
```json
{
  "result": "allow"
}
```

---

## 二、WebSocket 数据转发服务

**连接地址：** `ws://localhost:8889/ws/`

> Postman 支持 WebSocket 测试：点击 **New → WebSocket Request**

---

### 2.1 建立连接

1. 在 Postman 中创建 WebSocket Request
2. 输入地址：`ws://localhost:8889/ws/`
3. 点击 **Connect**

**连接成功后收到（无认证模式）：**
```json
{
  "type": "welcome",
  "message": "已连接到 PLC 数据转发服务（支持读写）",
  "timestamp": "2024-01-15T10:30:45.123Z"
}
```

**连接成功后收到（需认证模式）：**
```json
{
  "type": "authRequired",
  "timestamp": "2024-01-15T10:30:45.123Z",
  "message": "请发送认证信息: {\"type\":\"auth\",\"username\":\"...\",\"apiKey\":\"...\"}"
}
```

---

### 2.2 认证（如启用）

**发送消息：**
```json
{
  "type": "auth",
  "username": "admin",
  "apiKey": "your_api_key_here"
}
```

**认证成功响应：**
```json
{
  "type": "authResult",
  "success": true,
  "timestamp": "2024-01-15T10:30:45.123Z",
  "message": "认证成功"
}
```

**认证失败响应：**
```json
{
  "type": "authResult",
  "success": false,
  "timestamp": "2024-01-15T10:30:45.123Z",
  "message": "认证失败: 用户名或 API Key 无效"
}
```

> 认证超时：10 秒内未认证将被断开连接。

---

### 2.3 接收变量数据（服务端推送）

连接成功后，服务端会按采集周期自动推送 PLC 变量数据：

```json
{
  "type": "variables",
  "timestamp": "2024-01-15T10:30:45.123Z",
  "variables": [
    {
      "name": "温度",
      "address": "DB1.DBD0",
      "dataType": "Real",
      "value": 25.5,
      "stationName": "PLC1",
      "projectName": "项目A",
      "remark": "温度传感器"
    },
    {
      "name": "压力",
      "address": "DB1.DBD4",
      "dataType": "Real",
      "value": 101.3,
      "stationName": "PLC1",
      "projectName": "项目A",
      "remark": "压力传感器"
    }
  ]
}
```

---

### 2.4 发送写入请求

**发送消息：**
```json
{
  "type": "write",
  "requestId": "req-001",
  "stationName": "PLC1",
  "variableName": "温度设定值",
  "address": "DB1.DBD8",
  "dataType": "Real",
  "value": 30.0
}
```

| 字段 | 类型 | 必填 | 说明 |
|------|------|------|------|
| type | string | 是 | 固定值 `write` |
| requestId | string | 否 | 请求 ID（用于匹配响应） |
| stationName | string | 是 | PLC 站点名称 |
| variableName | string | 否 | 变量名称 |
| address | string | 是 | PLC 地址（如 `DB1.DBD8`） |
| dataType | string | 是 | 数据类型（`Bit`/`Byte`/`Word`/`DWord`/`Int`/`DInt`/`Real`/`String`） |
| value | any | 是 | 写入值 |

**写入成功响应：**
```json
{
  "type": "writeResult",
  "requestId": "req-001",
  "timestamp": "2024-01-15T10:30:45.123Z",
  "success": true,
  "message": "写入成功"
}
```

**写入失败响应（权限不足）：**
```json
{
  "type": "writeResult",
  "timestamp": "2024-01-15T10:30:45.123Z",
  "success": false,
  "message": "权限不足: 需要 plc:write 权限"
}
```

> 写入超时：30 秒。

---

### 2.5 接收写入日志（服务端推送）

当任何客户端执行写入操作时，所有连接的客户端都会收到写入日志：

```json
{
  "type": "writeLog",
  "timestamp": "2024-01-15T10:30:45.123Z",
  "writeLog": {
    "source": "WebSocket",
    "clientId": "192.168.1.100:12345",
    "stationName": "PLC1",
    "variableName": "温度设定值",
    "dataType": "Real",
    "writeValue": "30.0",
    "isSuccess": true,
    "resultMessage": "写入成功",
    "requestId": "req-001",
    "timestamp": "2024-01-15T10:30:45.123Z"
  }
}
```

---

### 2.6 错误消息

```json
{
  "type": "error",
  "timestamp": "2024-01-15T10:30:45.123Z",
  "message": "JSON解析错误: ..."
}
```

---

### 2.7 HTTP 访问 WebSocket 端口

浏览器直接访问 `http://localhost:8889/ws/` 可查看服务信息和 JavaScript 示例代码。

---

## 三、TCP 数据转发服务

**地址：** `localhost:8888`

> Postman 不直接支持 TCP 测试，建议使用以下工具：
> - **Postman** 的 gRPC/Socket 插件
> - **Packet Sender**（推荐）
> - **Hercules SETUP utility**
> - **netcat** (`nc localhost 8888`)
> - 自行编写的 TCP 客户端

---

### 3.1 连接方式

使用 TCP 客户端连接到 `localhost:8888`，每条消息以 `\n`（换行符）分隔。

---

### 3.2 消息格式

TCP 服务的消息格式与 WebSocket **完全一致**，区别仅在于传输协议：

| 消息类型 | 方向 | 说明 |
|----------|------|------|
| `welcome` / `authRequired` | 服务端 → 客户端 | 连接后首条消息 |
| `auth` | 客户端 → 服务端 | 认证请求 |
| `authResult` | 服务端 → 客户端 | 认证结果 |
| `variables` | 服务端 → 客户端 | 变量数据推送 |
| `write` | 客户端 → 服务端 | 写入请求 |
| `writeResult` | 服务端 → 客户端 | 写入结果 |
| `writeLog` | 服务端 → 客户端 | 写入日志推送 |
| `error` | 服务端 → 客户端 | 错误消息 |

**示例（发送写入请求）：**
```
{"type":"write","requestId":"req-001","stationName":"PLC1","address":"DB1.DBD8","dataType":"Real","value":30.0}\n
```

**示例（接收变量数据）：**
```
{"type":"variables","timestamp":"2024-01-15T10:30:45.123Z","variables":[{"name":"温度","address":"DB1.DBD0","dataType":"Real","value":25.5,"stationName":"PLC1","projectName":"项目A","remark":"温度传感器"}]}\n
```

---

## 四、MQTT 数据转发服务

**Broker 地址：** `localhost:1883`

> Postman 不直接支持 MQTT 测试，建议使用以下工具：
> - **MQTTX**（推荐，有 GUI）
> - **MQTT Explorer**
> - **mosquitto_pub / mosquitto_sub**（命令行）
> - 自行编写的 MQTT 客户端

---

### 4.1 连接配置

| 参数 | 值 |
|------|------|
| Broker 地址 | `localhost` |
| 端口 | `1883` |
| Client ID | 自定义（如 `postman_test_001`） |
| 用户名 | 外部用户 ID（如 `user123`） |
| 密码 | API Key |
| Keep Alive | 60 秒 |

---

### 4.2 Topic 结构

```
plc/{projectName}/{stationName}/data          ← 数据发布（订阅接收）
plc/{projectName}/{stationName}/write         ← 写入请求（发布发送）
plc/{projectName}/{stationName}/writeResult   ← 写入结果（订阅接收）
plc/operatorMessages                          ← 操作员消息（订阅接收）
```

**示例 Topic：**
```
plc/项目A/PLC1/data
plc/项目A/PLC1/write
plc/项目A/PLC1/writeResult
plc/operatorMessages
```

---

### 4.3 订阅数据（data）

**订阅 Topic：** `plc/+/+/data`（通配符订阅所有站点）或 `plc/项目A/PLC1/data`（指定站点）

**接收到的消息：**
```json
{
  "timestamp": "2024-01-15T10:30:45.123Z",
  "variables": [
    {
      "name": "温度",
      "address": "DB1.DBD0",
      "dataType": "Real",
      "value": 25.5,
      "remark": "温度传感器"
    },
    {
      "name": "压力",
      "address": "DB1.DBD4",
      "dataType": "Real",
      "value": 101.3,
      "remark": "压力传感器"
    }
  ]
}
```

---

### 4.4 发送写入请求（write）

**发布 Topic：** `plc/项目A/PLC1/write`

**发送消息：**
```json
{
  "requestId": "mqtt-req-001",
  "variableName": "温度设定值",
  "address": "DB1.DBD8",
  "dataType": "Real",
  "value": 30.0
}
```

| 字段 | 类型 | 必填 | 说明 |
|------|------|------|------|
| requestId | string | 否 | 请求 ID（用于匹配写入结果） |
| variableName | string | 否 | 变量名称 |
| address | string | 是 | PLC 地址 |
| dataType | string | 是 | 数据类型 |
| value | any | 是 | 写入值 |

---

### 4.5 接收写入结果（writeResult）

**订阅 Topic：** `plc/项目A/PLC1/writeResult`

**接收到的消息：**
```json
{
  "requestId": "mqtt-req-001",
  "success": true,
  "message": "写入成功"
}
```

---

### 4.6 接收操作员消息（operatorMessages）

**订阅 Topic：** `plc/operatorMessages`

**接收到的消息：**
```json
{
  "timestamp": "2024-01-15T10:30:45.123Z",
  "messages": [
    {
      "id": "msg_001",
      "title": "系统警报",
      "content": "温度超过阈值",
      "level": "warning",
      "createTime": "2024-01-15T10:30:45.123Z"
    }
  ]
}
```

---

## 附录

### A. 支持的 PLC 数据类型

| 数据类型 | 说明 | 示例值 |
|----------|------|--------|
| `Bit` | 布尔值 | `true` / `false` |
| `Byte` | 8 位无符号整数 | `255` |
| `Word` | 16 位无符号整数 | `65535` |
| `DWord` | 32 位无符号整数 | `4294967295` |
| `Int` | 16 位有符号整数 | `-32768` ~ `32767` |
| `DInt` | 32 位有符号整数 | `-2147483648` ~ `2147483647` |
| `Real` | 32 位浮点数 | `25.5` |
| `String` | 字符串 | `"Hello"` |

### B. 权限代码列表

| 权限代码 | 说明 |
|----------|------|
| `plc:read` | 读取 PLC 数据 |
| `plc:write` | 写入 PLC 数据 |

### C. 角色说明

| 角色名 | 说明 | 默认权限 |
|--------|------|----------|
| `Administrator` | 管理员 | 全部权限 + 系统配置 |
| `Operator` | 操作员 | 读取 + 写入 |
| `Viewer` | 观察者 | 仅读取 |

### D. 测试流程建议

1. **启动服务** → 在主程序中启动 RBAC API 服务（端口 8890）
2. **获取 API Key** → `GET /api/keys` 或通过程序界面查看
3. **测试用户管理** → 创建用户 → 分配角色 → 验证权限
4. **测试 WebSocket** → 连接 → 认证 → 接收数据 → 发送写入
5. **测试 MQTT** → 连接 Broker → 订阅 Topic → 发送写入请求
6. **查看日志** → `GET /api/logs` 和 `GET /api/writeLogs` 验证操作记录

### E. Postman 测试 WebSocket 步骤

1. 打开 Postman，点击左上角 **New**
2. 选择 **WebSocket**
3. 输入 URL：`ws://localhost:8889/ws/`
4. 点击 **Connect**
5. 在消息输入框中输入 JSON 消息并发送
6. 在消息列表中查看服务端推送的数据

### F. 常用 mosquitto 命令

```bash
# 订阅所有 PLC 数据
mosquitto_sub -h localhost -p 1883 -t "plc/#" -u "user123" -P "api_key"

# 订阅指定站点数据
mosquitto_sub -h localhost -p 1883 -t "plc/项目A/PLC1/data"

# 发送写入请求
mosquitto_pub -h localhost -p 1883 -t "plc/项目A/PLC1/write" \
  -m '{"requestId":"test-001","address":"DB1.DBD8","dataType":"Real","value":30.0}'

# 订阅写入结果
mosquitto_sub -h localhost -p 1883 -t "plc/项目A/PLC1/writeResult"
```
