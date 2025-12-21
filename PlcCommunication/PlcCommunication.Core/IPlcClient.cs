namespace PlcCommunication.Core
{
    /// <summary>
    /// 批量读取请求
    /// </summary>
    public class VariableReadRequest
    {
        /// <summary>
        /// 变量地址
        /// </summary>
        public string Address { get; set; } = string.Empty;

        /// <summary>
        /// 数据类型
        /// </summary>
        public PlcDataType DataType { get; set; }

        /// <summary>
        /// 构造函数
        /// </summary>
        public VariableReadRequest() { }

        /// <summary>
        /// 构造函数
        /// </summary>
        /// <param name="address">变量地址</param>
        /// <param name="dataType">数据类型</param>
        public VariableReadRequest(string address, PlcDataType dataType)
        {
            Address = address;
            DataType = dataType;
        }
    }

    /// <summary>
    /// 通用PLC通信客户端接口
    /// </summary>
    public interface IPlcClient : IDisposable
    {
        /// <summary>
        /// 是否已连接
        /// </summary>
        bool IsConnected { get; }

        /// <summary>
        /// 协议类型
        /// </summary>
        ProtocolType Protocol { get; }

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
        /// <param name="address">地址</param>
        /// <returns>读取的值</returns>
        Task<bool> ReadBoolAsync(string address);

        /// <summary>
        /// 读取字节（Byte）
        /// </summary>
        /// <param name="address">地址</param>
        /// <returns>读取的值</returns>
        Task<byte> ReadByteAsync(string address);

        /// <summary>
        /// 读取字（Word/UInt16）
        /// </summary>
        /// <param name="address">地址</param>
        /// <returns>读取的值</returns>
        Task<ushort> ReadWordAsync(string address);

        /// <summary>
        /// 读取双字（DWord/UInt32）
        /// </summary>
        /// <param name="address">地址</param>
        /// <returns>读取的值</returns>
        Task<uint> ReadDWordAsync(string address);

        /// <summary>
        /// 读取整数（Int16）
        /// </summary>
        /// <param name="address">地址</param>
        /// <returns>读取的值</returns>
        Task<short> ReadIntAsync(string address);

        /// <summary>
        /// 读取双整数（Int32）
        /// </summary>
        /// <param name="address">地址</param>
        /// <returns>读取的值</returns>
        Task<int> ReadDIntAsync(string address);

        /// <summary>
        /// 读取实数（Float）
        /// </summary>
        /// <param name="address">地址</param>
        /// <returns>读取的值</returns>
        Task<float> ReadRealAsync(string address);

        /// <summary>
        /// 写入位（Bool）
        /// </summary>
        /// <param name="address">地址</param>
        /// <param name="value">要写入的值</param>
        Task WriteBoolAsync(string address, bool value);

        /// <summary>
        /// 写入字节（Byte）
        /// </summary>
        /// <param name="address">地址</param>
        /// <param name="value">要写入的值</param>
        Task WriteByteAsync(string address, byte value);

        /// <summary>
        /// 写入字（Word/UInt16）
        /// </summary>
        /// <param name="address">地址</param>
        /// <param name="value">要写入的值</param>
        Task WriteWordAsync(string address, ushort value);

        /// <summary>
        /// 写入双字（DWord/UInt32）
        /// </summary>
        /// <param name="address">地址</param>
        /// <param name="value">要写入的值</param>
        Task WriteDWordAsync(string address, uint value);

        /// <summary>
        /// 写入整数（Int16）
        /// </summary>
        /// <param name="address">地址</param>
        /// <param name="value">要写入的值</param>
        Task WriteIntAsync(string address, short value);

        /// <summary>
        /// 写入双整数（Int32）
        /// </summary>
        /// <param name="address">地址</param>
        /// <param name="value">要写入的值</param>
        Task WriteDIntAsync(string address, int value);

        /// <summary>
        /// 写入实数（Float）
        /// </summary>
        /// <param name="address">地址</param>
        /// <param name="value">要写入的值</param>
        Task WriteRealAsync(string address, float value);

        /// <summary>
        /// 批量读取多个变量（高性能）
        /// </summary>
        /// <param name="requests">变量读取请求列表</param>
        /// <returns>地址与值的字典，读取失败的变量值为null</returns>
        Task<Dictionary<string, object?>> ReadBatchAsync(IEnumerable<VariableReadRequest> requests);
    }
}
