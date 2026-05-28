namespace PlcCommunication.Core
{
    /// <summary>
    /// 通讯协议类型枚举
    /// </summary>
    public enum ProtocolType
    {
        /// <summary>
        /// 西门子S7协议
        /// </summary>
        S7 = 0,

        /// <summary>
        /// S7CommPlusDriver鍗忚
        /// </summary>
        S7COMM = 3,

        /// <summary>
        /// Modbus TCP协议
        /// </summary>
        ModbusTcp = 1,

        /// <summary>
        /// OPC UA协议
        /// </summary>
        OpcUa = 2
    }

    /// <summary>
    /// Modbus寄存器类型枚举
    /// </summary>
    public enum ModbusRegisterType
    {
        /// <summary>
        /// 线圈（可读写，1位）- 功能码01/05/15
        /// </summary>
        Coil = 0,

        /// <summary>
        /// 离散输入（只读，1位）- 功能码02
        /// </summary>
        DiscreteInput = 1,

        /// <summary>
        /// 保持寄存器（可读写，16位）- 功能码03/06/16
        /// </summary>
        HoldingRegister = 3,

        /// <summary>
        /// 输入寄存器（只读，16位）- 功能码04
        /// </summary>
        InputRegister = 4
    }

    /// <summary>
    /// PLC CPU类型枚举
    /// </summary>
    public enum PlcCpuType
    {
        /// <summary>
        /// S7-200
        /// </summary>
        S7200 = 0,

        /// <summary>
        /// S7-300
        /// </summary>
        S7300 = 1,

        /// <summary>
        /// S7-400
        /// </summary>
        S7400 = 2,

        /// <summary>
        /// S7-1200
        /// </summary>
        S71200 = 3,

        /// <summary>
        /// S7-1500
        /// </summary>
        S71500 = 4
    }

    /// <summary>
    /// PLC数据类型枚举
    /// </summary>
    public enum PlcDataType
    {
        /// <summary>
        /// 位（Bool）
        /// </summary>
        Bit,

        /// <summary>
        /// 字节（Byte）
        /// </summary>
        Byte,

        /// <summary>
        /// 字（Word/UInt16）
        /// </summary>
        Word,

        /// <summary>
        /// 双字（DWord/UInt32）
        /// </summary>
        DWord,

        /// <summary>
        /// 整数（Int16）
        /// </summary>
        Int,

        /// <summary>
        /// 双整数（Int32）
        /// </summary>
        DInt,

        /// <summary>
        /// 实数（Float）
        /// </summary>
        Real,

        /// <summary>
        /// 字符串（String）
        /// </summary>
        String
    }

    /// <summary>
    /// PLC连接配置
    /// </summary>
    public class PlcConnectionConfig
    {
        /// <summary>
        /// PLC IP地址
        /// </summary>
        public string IpAddress { get; set; } = string.Empty;

        /// <summary>
        /// CPU类型
        /// </summary>
        public PlcCpuType CpuType { get; set; } = PlcCpuType.S71200;

        /// <summary>
        /// 机架号（Rack），默认0
        /// </summary>
        public short Rack { get; set; } = 0;

        /// <summary>
        /// 槽号（Slot），默认1
        /// </summary>
        public short Slot { get; set; } = 1;

        /// <summary>
        /// 连接超时时间（毫秒），默认5000
        /// </summary>
        public int Timeout { get; set; } = 5000;

        /// <summary>
        /// S7CommPlusDriver鐢ㄦ埛鍚嶏紙鍙€夛級
        /// </summary>
        public string UserName { get; set; } = string.Empty;

        /// <summary>
        /// S7CommPlusDriver瀵嗙爜锛堝彲閫夛級
        /// </summary>
        public string Password { get; set; } = string.Empty;

        /// <summary>
        /// S7CommPlusDriver connection pool size. Default 4.
        /// </summary>
        public int S7CommPlusPoolSize { get; set; } = 4;
    }

    /// <summary>
    /// PLC通信接口
    /// </summary>
    public interface IS7Client : IDisposable
    {
        /// <summary>
        /// 是否已连接
        /// </summary>
        bool IsConnected { get; }

        /// <summary>
        /// 连接配置
        /// </summary>
        PlcConnectionConfig Config { get; }

        /// <summary>
        /// 连接PLC
        /// </summary>
        /// <returns>连接是否成功</returns>
        Task<bool> ConnectAsync();

        /// <summary>
        /// 断开连接
        /// </summary>
        Task DisconnectAsync();

        /// <summary>
        /// 检测连接是否真的可用（通过实际通信验证）
        /// </summary>
        /// <returns>连接是否可用</returns>
        Task<bool> CheckConnectionAsync();

        /// <summary>
        /// 读取位（Bool）
        /// </summary>
        /// <param name="address">地址，如 "M0.0", "DB1.DBX0.0"</param>
        /// <returns>读取的值</returns>
        Task<bool> ReadBoolAsync(string address);

        /// <summary>
        /// 读取字节（Byte）
        /// </summary>
        /// <param name="address">地址，如 "MB0", "DB1.DBB0"</param>
        /// <returns>读取的值</returns>
        Task<byte> ReadByteAsync(string address);

        /// <summary>
        /// 读取字（Word/UInt16）
        /// </summary>
        /// <param name="address">地址，如 "MW0", "DB1.DBW0"</param>
        /// <returns>读取的值</returns>
        Task<ushort> ReadWordAsync(string address);

        /// <summary>
        /// 读取双字（DWord/UInt32）
        /// </summary>
        /// <param name="address">地址，如 "MD0", "DB1.DBD0"</param>
        /// <returns>读取的值</returns>
        Task<uint> ReadDWordAsync(string address);

        /// <summary>
        /// 读取整数（Int16）
        /// </summary>
        /// <param name="address">地址，如 "MW0", "DB1.DBW0"</param>
        /// <returns>读取的值</returns>
        Task<short> ReadIntAsync(string address);

        /// <summary>
        /// 读取双整数（Int32）
        /// </summary>
        /// <param name="address">地址，如 "MD0", "DB1.DBD0"</param>
        /// <returns>读取的值</returns>
        Task<int> ReadDIntAsync(string address);

        /// <summary>
        /// 读取实数（Float）
        /// </summary>
        /// <param name="address">地址，如 "MD0", "DB1.DBD0"</param>
        /// <returns>读取的值</returns>
        Task<float> ReadRealAsync(string address);

        /// <summary>
        /// 读取字符串
        /// </summary>
        /// <param name="address">地址，如 "DB1.DBX0.0"</param>
        /// <param name="length">字符串长度</param>
        /// <returns>读取的值</returns>
        Task<string> ReadStringAsync(string address, int length);

        /// <summary>
        /// 批量读取数据
        /// </summary>
        /// <param name="address">起始地址</param>
        /// <param name="count">读取数量（字节）</param>
        /// <returns>读取的字节数组</returns>
        Task<byte[]> ReadBytesAsync(string address, int count);

        /// <summary>
        /// 写入位（Bool）
        /// </summary>
        /// <param name="address">地址，如 "M0.0", "DB1.DBX0.0"</param>
        /// <param name="value">要写入的值</param>
        Task WriteBoolAsync(string address, bool value);

        /// <summary>
        /// 写入字节（Byte）
        /// </summary>
        /// <param name="address">地址，如 "MB0", "DB1.DBB0"</param>
        /// <param name="value">要写入的值</param>
        Task WriteByteAsync(string address, byte value);

        /// <summary>
        /// 写入字（Word/UInt16）
        /// </summary>
        /// <param name="address">地址，如 "MW0", "DB1.DBW0"</param>
        /// <param name="value">要写入的值</param>
        Task WriteWordAsync(string address, ushort value);

        /// <summary>
        /// 写入双字（DWord/UInt32）
        /// </summary>
        /// <param name="address">地址，如 "MD0", "DB1.DBD0"</param>
        /// <param name="value">要写入的值</param>
        Task WriteDWordAsync(string address, uint value);

        /// <summary>
        /// 写入整数（Int16）
        /// </summary>
        /// <param name="address">地址，如 "MW0", "DB1.DBW0"</param>
        /// <param name="value">要写入的值</param>
        Task WriteIntAsync(string address, short value);

        /// <summary>
        /// 写入双整数（Int32）
        /// </summary>
        /// <param name="address">地址，如 "MD0", "DB1.DBD0"</param>
        /// <param name="value">要写入的值</param>
        Task WriteDIntAsync(string address, int value);

        /// <summary>
        /// 写入实数（Float）
        /// </summary>
        /// <param name="address">地址，如 "MD0", "DB1.DBD0"</param>
        /// <param name="value">要写入的值</param>
        Task WriteRealAsync(string address, float value);

        /// <summary>
        /// 写入字符串
        /// </summary>
        /// <param name="address">地址，如 "DB1.DBX0.0"</param>
        /// <param name="value">要写入的值</param>
        Task WriteStringAsync(string address, string value);

        /// <summary>
        /// 批量写入数据
        /// </summary>
        /// <param name="address">起始地址</param>
        /// <param name="data">要写入的字节数组</param>
        Task WriteBytesAsync(string address, byte[] data);
    }

    #region OPC UA 相关枚举和配置

    /// <summary>
    /// OPC UA 安全策略
    /// </summary>
    public enum OpcUaSecurityPolicy
    {
        /// <summary>
        /// 无安全策略
        /// </summary>
        None,

        /// <summary>
        /// Basic256
        /// </summary>
        Basic256,

        /// <summary>
        /// Basic256Sha256
        /// </summary>
        Basic256Sha256,

        /// <summary>
        /// Aes128Sha256RsaOaep
        /// </summary>
        Aes128Sha256RsaOaep,

        /// <summary>
        /// Aes256Sha256RsaPss
        /// </summary>
        Aes256Sha256RsaPss
    }

    /// <summary>
    /// OPC UA 安全模式
    /// </summary>
    public enum OpcUaSecurityMode
    {
        /// <summary>
        /// 无安全模式
        /// </summary>
        None,

        /// <summary>
        /// 仅签名
        /// </summary>
        Sign,

        /// <summary>
        /// 签名并加密
        /// </summary>
        SignAndEncrypt
    }

    /// <summary>
    /// OPC UA 用户认证类型
    /// </summary>
    public enum OpcUaAuthType
    {
        /// <summary>
        /// 匿名认证
        /// </summary>
        Anonymous,

        /// <summary>
        /// 用户名密码认证
        /// </summary>
        UserNamePassword,

        /// <summary>
        /// 证书认证
        /// </summary>
        Certificate
    }

    /// <summary>
    /// OPC UA 采集模式
    /// </summary>
    public enum OpcUaCollectionMode
    {
        /// <summary>
        /// 轮询模式（与 S7/Modbus 一致，定时批量读取）
        /// </summary>
        Polling,

        /// <summary>
        /// 订阅模式（服务器推送数据变化）
        /// </summary>
        Subscription
    }

    /// <summary>
    /// OPC UA 订阅配置
    /// </summary>
    public class OpcUaSubscriptionConfig
    {
        /// <summary>
        /// 发布间隔（毫秒），服务器向客户端推送数据的频率
        /// 默认: 1000ms
        /// </summary>
        public int PublishingInterval { get; set; } = 1000;

        /// <summary>
        /// 采样间隔（毫秒），服务器采集数据的频率
        /// 0 表示使用服务器最快采样率
        /// -1 表示使用 PublishingInterval
        /// 默认: -1
        /// </summary>
        public int SamplingInterval { get; set; } = -1;

        /// <summary>
        /// 队列大小，每个监控项缓存的数据变化条数
        /// 默认: 1 (只保留最新值)
        /// </summary>
        public uint QueueSize { get; set; } = 1;

        /// <summary>
        /// 是否丢弃旧数据（当队列满时）
        /// 默认: true
        /// </summary>
        public bool DiscardOldest { get; set; } = true;

        /// <summary>
        /// 绝对死区值（模拟量变化阈值）
        /// 0 表示禁用死区过滤
        /// 默认: 0
        /// </summary>
        public double DeadbandValue { get; set; } = 0;

        /// <summary>
        /// 保活计数（多少个发布周期未收到数据后认为订阅失效）
        /// 默认: 10
        /// </summary>
        public uint KeepAliveCount { get; set; } = 10;

        /// <summary>
        /// 最大监控项数量（每个订阅）
        /// 默认: 10000
        /// </summary>
        public int MaxMonitoredItemsPerSubscription { get; set; } = 10000;
    }

    /// <summary>
    /// OPC UA 连接配置
    /// </summary>
    public class OpcUaConnectionConfig
    {
        /// <summary>
        /// 服务器端点 URL（如：opc.tcp://192.168.1.100:4840）
        /// </summary>
        public string EndpointUrl { get; set; } = string.Empty;

        /// <summary>
        /// 安全策略
        /// </summary>
        public OpcUaSecurityPolicy SecurityPolicy { get; set; } = OpcUaSecurityPolicy.None;

        /// <summary>
        /// 安全模式
        /// </summary>
        public OpcUaSecurityMode SecurityMode { get; set; } = OpcUaSecurityMode.None;

        /// <summary>
        /// 认证类型
        /// </summary>
        public OpcUaAuthType AuthType { get; set; } = OpcUaAuthType.Anonymous;

        /// <summary>
        /// 用户名（当 AuthType 为 UserNamePassword 时使用）
        /// </summary>
        public string? UserName { get; set; }

        /// <summary>
        /// 密码（当 AuthType 为 UserNamePassword 时使用）
        /// </summary>
        public string? Password { get; set; }

        /// <summary>
        /// 连接超时（毫秒），默认10000
        /// </summary>
        public int Timeout { get; set; } = 10000;

        /// <summary>
        /// 会话超时（毫秒），默认30000
        /// </summary>
        public uint SessionTimeout { get; set; } = 30000;

        /// <summary>
        /// 自动重连
        /// </summary>
        public bool AutoReconnect { get; set; } = true;

        /// <summary>
        /// 重连间隔（毫秒），默认5000
        /// </summary>
        public int ReconnectInterval { get; set; } = 5000;

        /// <summary>
        /// 应用程序名称
        /// </summary>
        public string ApplicationName { get; set; } = "PlcCommunication.OpcUaClient";

        /// <summary>
        /// 采集模式（轮询或订阅）
        /// </summary>
        public OpcUaCollectionMode CollectionMode { get; set; } = OpcUaCollectionMode.Polling;

        /// <summary>
        /// 订阅配置（当 CollectionMode 为 Subscription 时使用）
        /// </summary>
        public OpcUaSubscriptionConfig? SubscriptionConfig { get; set; }
    }

    #endregion
}
