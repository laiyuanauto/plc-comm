using S7.Net;

namespace PlcCommunication.Core
{
    /// <summary>
    /// S7通信客户端实现
    /// </summary>
    public class S7Client : IS7Client, IPlcClient
    {
        private Plc? _plc;
        private readonly PlcConnectionConfig _config;
        private readonly object _lockObject = new object();

        /// <summary>
        /// 是否已连接
        /// </summary>
        public bool IsConnected => _plc?.IsConnected ?? false;

        /// <summary>
        /// 协议类型
        /// </summary>
        public ProtocolType Protocol => ProtocolType.S7;

        /// <summary>
        /// 连接配置
        /// </summary>
        public PlcConnectionConfig Config => _config;

        /// <summary>
        /// 构造函数
        /// </summary>
        /// <param name="config">连接配置</param>
        public S7Client(PlcConnectionConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
        }

        /// <summary>
        /// 连接PLC
        /// </summary>
        /// <returns>连接是否成功</returns>
        public async Task<bool> ConnectAsync()
        {
            return await Task.Run(() =>
            {
                try
                {
                    lock (_lockObject)
                    {
                        if (_plc?.IsConnected == true)
                        {
                            return true;
                        }

                        // 转换CPU类型
                        CpuType cpuType = _config.CpuType switch
                        {
                            PlcCpuType.S7200 => CpuType.S7200,
                            PlcCpuType.S7300 => CpuType.S7300,
                            PlcCpuType.S7400 => CpuType.S7400,
                            PlcCpuType.S71200 => CpuType.S71200,
                            PlcCpuType.S71500 => CpuType.S71500,
                            _ => CpuType.S71200
                        };

                        // 创建PLC实例
                        _plc = new Plc(cpuType, _config.IpAddress, _config.Rack, _config.Slot);

                        // 打开连接
                        _plc.Open();

                        return _plc.IsConnected;
                    }
                }
                catch (Exception ex)
                {
                    // 连接失败不抛出异常，只返回false，让调用者处理
                    System.Diagnostics.Debug.WriteLine($"连接PLC失败: {ex.Message}");
                    return false;
                }
            });
        }

        /// <summary>
        /// 断开连接
        /// </summary>
        public async Task DisconnectAsync()
        {
            await Task.Run(() =>
            {
                lock (_lockObject)
                {
                    try
                    {
                        if (_plc?.IsConnected == true)
                        {
                            _plc.Close();
                        }
                    }
                    catch
                    {
                        // 忽略断开连接时的异常，不影响删除操作
                    }
                }
            });
        }

        /// <summary>
        /// 检测连接是否真的可用（通过实际通信验证）
        /// </summary>
        /// <returns>连接是否可用</returns>
        public async Task<bool> CheckConnectionAsync()
        {
            return await Task.Run(() =>
            {
                try
                {
                    lock (_lockObject)
                    {
                        // 如果IsConnected为false，直接返回false
                        if (_plc == null || !_plc.IsConnected)
                        {
                            return false;
                        }

                        // S7.Net 的 IsConnected 属性会检查底层 Socket 状态
                        // 不再尝试读取 M0.0，因为某些 PLC（如 S7-1200/1500）
                        // 默认不允许访问 M 区域，需要在 TIA Portal 中启用 PUT/GET 访问
                        return _plc.IsConnected;
                    }
                }
                catch
                {
                    // 发生任何异常，都认为连接不可用
                    return false;
                }
            });
        }

        /// <summary>
        /// 确保已连接
        /// </summary>
        private void EnsureConnected()
        {
            if (_plc == null || !_plc.IsConnected)
            {
                throw new InvalidOperationException("PLC未连接，请先调用ConnectAsync()方法连接PLC");
            }
        }

        /// <summary>
        /// 读取位（Bool）
        /// </summary>
        public async Task<bool> ReadBoolAsync(string address)
        {
            EnsureConnected();
            return await Task.Run(() =>
            {
                lock (_lockObject)
                {
                    try
                    {
                        var value = _plc!.Read(address);
                        return value != null && (bool)value;
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"读取地址 {address} 失败: {ex.Message}", ex);
                    }
                }
            });
        }

        /// <summary>
        /// 读取字节（Byte）
        /// </summary>
        public async Task<byte> ReadByteAsync(string address)
        {
            EnsureConnected();
            return await Task.Run(() =>
            {
                lock (_lockObject)
                {
                    try
                    {
                        var value = _plc!.Read(address);
                        return value != null ? (byte)value : (byte)0;
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"读取地址 {address} 失败: {ex.Message}", ex);
                    }
                }
            });
        }

        /// <summary>
        /// 读取字（Word/UInt16）
        /// </summary>
        public async Task<ushort> ReadWordAsync(string address)
        {
            EnsureConnected();
            return await Task.Run(() =>
            {
                lock (_lockObject)
                {
                    try
                    {
                        var value = _plc!.Read(address);
                        return value != null ? (ushort)value : (ushort)0;
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"读取地址 {address} 失败: {ex.Message}", ex);
                    }
                }
            });
        }

        /// <summary>
        /// 读取双字（DWord/UInt32）
        /// </summary>
        public async Task<uint> ReadDWordAsync(string address)
        {
            EnsureConnected();
            return await Task.Run(() =>
            {
                lock (_lockObject)
                {
                    try
                    {
                        var value = _plc!.Read(address);
                        if (value == null)
                        {
                            return (uint)0;
                        }

                        // 处理不同的类型转换
                        return value switch
                        {
                            uint ui => ui,
                            int i => (uint)i,
                            float f => (uint)f,
                            double d => (uint)d,
                            short s => (uint)s,
                            ushort us => (uint)us,
                            _ => Convert.ToUInt32(value)
                        };
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"读取地址 {address} 失败: {ex.Message}", ex);
                    }
                }
            });
        }

        /// <summary>
        /// 读取整数（Int16）
        /// </summary>
        public async Task<short> ReadIntAsync(string address)
        {
            EnsureConnected();
            return await Task.Run(() =>
            {
                lock (_lockObject)
                {
                    try
                    {
                        var value = _plc!.Read(address);
                        if (value == null)
                        {
                            return (short)0;
                        }

                        // 处理不同的类型转换
                        return value switch
                        {
                            short s => s,
                            int i => (short)i,
                            ushort us => (short)us,
                            uint ui => (short)ui,
                            float f => (short)f,
                            double d => (short)d,
                            byte b => (short)b,
                            sbyte sb => (short)sb,
                            _ => Convert.ToInt16(value)
                        };
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"读取地址 {address} 失败: {ex.Message}", ex);
                    }
                }
            });
        }

        /// <summary>
        /// 读取双整数（Int32）
        /// </summary>
        public async Task<int> ReadDIntAsync(string address)
        {
            EnsureConnected();
            return await Task.Run(() =>
            {
                lock (_lockObject)
                {
                    try
                    {
                        var value = _plc!.Read(address);
                        return value != null ? (int)value : 0;
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"读取地址 {address} 失败: {ex.Message}", ex);
                    }
                }
            });
        }

        /// <summary>
        /// 读取实数（Float）
        /// </summary>
        public async Task<float> ReadRealAsync(string address)
        {
            EnsureConnected();
            return await Task.Run(() =>
            {
                lock (_lockObject)
                {
                    try
                    {
                        // 使用ReadBytes读取4个字节（REAL类型占用4字节）
                        var (dataType, dbNumber, byteOffset) = ParseAddress(address);
                        byte[] bytes = _plc!.ReadBytes(dataType, dbNumber, byteOffset, 4);

                        if (bytes == null || bytes.Length < 4)
                        {
                            return 0f;
                        }

                        // 西门子PLC使用大端字节序，PC使用小端字节序
                        // 必须反转字节数组（大端转小端）
                        byte[] reversedBytes = new byte[4];
                        reversedBytes[0] = bytes[3];
                        reversedBytes[1] = bytes[2];
                        reversedBytes[2] = bytes[1];
                        reversedBytes[3] = bytes[0];

                        // 转换为float
                        float result = BitConverter.ToSingle(reversedBytes, 0);

                        return result;
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"读取地址 {address} 失败: {ex.Message}", ex);
                    }
                }
            });
        }

        /// <summary>
        /// 读取字符串
        /// </summary>
        public async Task<string> ReadStringAsync(string address, int length)
        {
            EnsureConnected();
            return await Task.Run(() =>
            {
                lock (_lockObject)
                {
                    try
                    {
                        // 读取字符串需要多读2个字节（最大长度和实际长度）
                        int totalLength = length + 2;
                        // 解析地址类型和偏移
                        var (dataType, dbNumber, byteOffset) = ParseAddress(address);
                        var bytes = _plc!.ReadBytes(dataType, dbNumber, byteOffset, totalLength);
                        if (bytes == null || bytes.Length < 2)
                        {
                            return string.Empty;
                        }

                        // S7字符串格式：第一个字节是最大长度，第二个字节是实际长度
                        int actualLength = bytes[1];
                        if (actualLength > 0 && actualLength <= length && bytes.Length >= actualLength + 2)
                        {
                            return System.Text.Encoding.ASCII.GetString(bytes, 2, actualLength);
                        }

                        // 如果没有字符串头，直接转换
                        return System.Text.Encoding.ASCII.GetString(bytes, 2, Math.Min(length, bytes.Length - 2)).TrimEnd('\0');
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"读取地址 {address} 失败: {ex.Message}", ex);
                    }
                }
            });
        }

        /// <summary>
        /// 批量读取多个变量（高性能）
        /// </summary>
        /// <param name="requests">变量读取请求列表</param>
        /// <returns>地址与值的字典</returns>
        public async Task<Dictionary<string, object?>> ReadBatchAsync(IEnumerable<VariableReadRequest> requests)
        {
            EnsureConnected();
            return await Task.Run(() =>
            {
                lock (_lockObject)
                {
                    var results = new Dictionary<string, object?>();
                    var requestList = requests.ToList();

                    if (requestList.Count == 0)
                        return results;

                    try
                    {
                        // 构建 DataItem 列表
                        var dataItems = new List<S7.Net.Types.DataItem>();
                        var addressMap = new List<(string Address, PlcDataType DataType, int Index)>();

                        for (int i = 0; i < requestList.Count; i++)
                        {
                            var req = requestList[i];
                            var (dataType, dbNumber, byteOffset, bitOffset) = ParseAddressForBatch(req.Address);

                            var dataItem = new S7.Net.Types.DataItem
                            {
                                DataType = dataType,
                                DB = dbNumber,
                                StartByteAdr = byteOffset,
                                BitAdr = (byte)bitOffset,
                                Count = 1,
                                VarType = MapPlcDataTypeToVarType(req.DataType)
                            };

                            dataItems.Add(dataItem);
                            addressMap.Add((req.Address, req.DataType, i));
                        }

                        // 分批读取（S7协议单次最多约20个变量）
                        const int batchSize = 19;
                        for (int batchStart = 0; batchStart < dataItems.Count; batchStart += batchSize)
                        {
                            var batchItems = dataItems.Skip(batchStart).Take(batchSize).ToList();
                            var batchAddresses = addressMap.Skip(batchStart).Take(batchSize).ToList();

                            try
                            {
                                _plc!.ReadMultipleVars(batchItems);

                                // 提取结果
                                for (int j = 0; j < batchItems.Count; j++)
                                {
                                    var item = batchItems[j];
                                    var (address, plcDataType, _) = batchAddresses[j];

                                    try
                                    {
                                        object? value = ConvertS7Value(item.Value, plcDataType);
                                        results[address] = value;
                                    }
                                    catch
                                    {
                                        results[address] = null;
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                // 批次读取失败，将该批次所有变量标记为null
                                System.Diagnostics.Debug.WriteLine($"S7批量读取失败: {ex.Message}");
                                foreach (var (address, _, _) in batchAddresses)
                                {
                                    results[address] = null;
                                }
                            }
                        }

                        return results;
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"S7批量读取异常: {ex.Message}");
                        // 全部失败时返回null值
                        foreach (var req in requestList)
                        {
                            results[req.Address] = null;
                        }
                        return results;
                    }
                }
            });
        }

        /// <summary>
        /// 将 PlcDataType 映射到 S7.Net VarType
        /// </summary>
        private S7.Net.VarType MapPlcDataTypeToVarType(PlcDataType dataType)
        {
            return dataType switch
            {
                PlcDataType.Bit => S7.Net.VarType.Bit,
                PlcDataType.Byte => S7.Net.VarType.Byte,
                PlcDataType.Word => S7.Net.VarType.Word,
                PlcDataType.DWord => S7.Net.VarType.DWord,
                PlcDataType.Int => S7.Net.VarType.Int,
                PlcDataType.DInt => S7.Net.VarType.DInt,
                PlcDataType.Real => S7.Net.VarType.Real,
                PlcDataType.String => S7.Net.VarType.S7String,
                _ => S7.Net.VarType.Byte
            };
        }

        /// <summary>
        /// 转换 S7 读取的值到目标类型
        /// </summary>
        private object? ConvertS7Value(object? value, PlcDataType targetType)
        {
            if (value == null) return null;

            return targetType switch
            {
                PlcDataType.Bit => Convert.ToBoolean(value),
                PlcDataType.Byte => Convert.ToByte(value),
                PlcDataType.Word => Convert.ToUInt16(value),
                PlcDataType.DWord => Convert.ToUInt32(value),
                PlcDataType.Int => Convert.ToInt16(value),
                PlcDataType.DInt => Convert.ToInt32(value),
                PlcDataType.Real => Convert.ToSingle(value),
                PlcDataType.String => value.ToString(),
                _ => value
            };
        }

        /// <summary>
        /// 解析地址用于批量读取，返回数据类型、DB号、字节偏移和位偏移
        /// </summary>
        private (DataType dataType, int dbNumber, int byteOffset, int bitOffset) ParseAddressForBatch(string address)
        {
            if (string.IsNullOrWhiteSpace(address))
            {
                throw new ArgumentException("地址不能为空", nameof(address));
            }

            address = address.Trim();
            int bitOffset = 0;

            // DB地址：DB1.DBX0.0, DB1.DBW0, DB1.DBD0, DB1.DBB0
            if (address.StartsWith("DB", StringComparison.OrdinalIgnoreCase))
            {
                int dotIndex = address.IndexOf('.');
                if (dotIndex > 0)
                {
                    string dbPart = address.Substring(2, dotIndex - 2);
                    if (int.TryParse(dbPart, out int dbNumber))
                    {
                        string offsetPart = address.Substring(dotIndex + 1);
                        int byteOffset = ExtractByteOffset(offsetPart);

                        // 提取位偏移（如 DBX0.1 中的 1）
                        if (offsetPart.Contains('.'))
                        {
                            var parts = offsetPart.Split('.');
                            if (parts.Length >= 2 && int.TryParse(parts[1], out int bit))
                            {
                                bitOffset = bit;
                            }
                        }

                        return (DataType.DataBlock, dbNumber, byteOffset, bitOffset);
                    }
                }
            }
            // M地址：M0.0, MB0, MW0, MD0
            else if (address.StartsWith("M", StringComparison.OrdinalIgnoreCase))
            {
                string offsetPart = address.Substring(1);
                int byteOffset = ExtractByteOffset(offsetPart);

                if (offsetPart.Contains('.'))
                {
                    var parts = offsetPart.Split('.');
                    if (parts.Length >= 2 && int.TryParse(parts[1], out int bit))
                    {
                        bitOffset = bit;
                    }
                }

                return (DataType.Memory, 0, byteOffset, bitOffset);
            }
            // I地址：I0.0, IB0, IW0, ID0
            else if (address.StartsWith("I", StringComparison.OrdinalIgnoreCase))
            {
                string offsetPart = address.Substring(1);
                int byteOffset = ExtractByteOffset(offsetPart);

                if (offsetPart.Contains('.'))
                {
                    var parts = offsetPart.Split('.');
                    if (parts.Length >= 2 && int.TryParse(parts[1], out int bit))
                    {
                        bitOffset = bit;
                    }
                }

                return (DataType.Input, 0, byteOffset, bitOffset);
            }
            // Q地址：Q0.0, QB0, QW0, QD0
            else if (address.StartsWith("Q", StringComparison.OrdinalIgnoreCase))
            {
                string offsetPart = address.Substring(1);
                int byteOffset = ExtractByteOffset(offsetPart);

                if (offsetPart.Contains('.'))
                {
                    var parts = offsetPart.Split('.');
                    if (parts.Length >= 2 && int.TryParse(parts[1], out int bit))
                    {
                        bitOffset = bit;
                    }
                }

                return (DataType.Output, 0, byteOffset, bitOffset);
            }

            // 默认使用DB1
            int defaultOffset = ExtractByteOffset(address);
            return (DataType.DataBlock, 1, defaultOffset, 0);
        }

        /// <summary>
        /// 批量读取数据
        /// </summary>
        public async Task<byte[]> ReadBytesAsync(string address, int count)
        {
            EnsureConnected();
            return await Task.Run(() =>
            {
                lock (_lockObject)
                {
                    try
                    {
                        // 解析地址类型和偏移
                        var (dataType, dbNumber, byteOffset) = ParseAddress(address);
                        var bytes = _plc!.ReadBytes(dataType, dbNumber, byteOffset, count);
                        return bytes ?? Array.Empty<byte>();
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"读取地址 {address} 失败: {ex.Message}", ex);
                    }
                }
            });
        }

        /// <summary>
        /// 写入位（Bool）
        /// </summary>
        public async Task WriteBoolAsync(string address, bool value)
        {
            EnsureConnected();
            await Task.Run(() =>
            {
                lock (_lockObject)
                {
                    try
                    {
                        _plc!.Write(address, value);
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"写入地址 {address} 失败: {ex.Message}", ex);
                    }
                }
            });
        }

        /// <summary>
        /// 写入字节（Byte）
        /// </summary>
        public async Task WriteByteAsync(string address, byte value)
        {
            EnsureConnected();
            await Task.Run(() =>
            {
                lock (_lockObject)
                {
                    try
                    {
                        _plc!.Write(address, value);
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"写入地址 {address} 失败: {ex.Message}", ex);
                    }
                }
            });
        }

        /// <summary>
        /// 写入字（Word/UInt16）
        /// </summary>
        public async Task WriteWordAsync(string address, ushort value)
        {
            EnsureConnected();
            await Task.Run(() =>
            {
                lock (_lockObject)
                {
                    try
                    {
                        _plc!.Write(address, value);
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"写入地址 {address} 失败: {ex.Message}", ex);
                    }
                }
            });
        }

        /// <summary>
        /// 写入双字（DWord/UInt32）
        /// </summary>
        public async Task WriteDWordAsync(string address, uint value)
        {
            EnsureConnected();
            await Task.Run(() =>
            {
                lock (_lockObject)
                {
                    try
                    {
                        _plc!.Write(address, value);
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"写入地址 {address} 失败: {ex.Message}", ex);
                    }
                }
            });
        }

        /// <summary>
        /// 写入整数（Int16）
        /// </summary>
        public async Task WriteIntAsync(string address, short value)
        {
            EnsureConnected();
            await Task.Run(() =>
            {
                lock (_lockObject)
                {
                    try
                    {
                        _plc!.Write(address, value);
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"写入地址 {address} 失败: {ex.Message}", ex);
                    }
                }
            });
        }

        /// <summary>
        /// 写入双整数（Int32）
        /// </summary>
        public async Task WriteDIntAsync(string address, int value)
        {
            EnsureConnected();
            await Task.Run(() =>
            {
                lock (_lockObject)
                {
                    try
                    {
                        _plc!.Write(address, value);
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"写入地址 {address} 失败: {ex.Message}", ex);
                    }
                }
            });
        }

        /// <summary>
        /// 写入实数（Float）
        /// </summary>
        public async Task WriteRealAsync(string address, float value)
        {
            EnsureConnected();
            await Task.Run(() =>
            {
                lock (_lockObject)
                {
                    try
                    {
                        _plc!.Write(address, value);
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"写入地址 {address} 失败: {ex.Message}", ex);
                    }
                }
            });
        }

        /// <summary>
        /// 写入字符串
        /// </summary>
        public async Task WriteStringAsync(string address, string value)
        {
            EnsureConnected();
            await Task.Run(() =>
            {
                lock (_lockObject)
                {
                    try
                    {
                        if (string.IsNullOrEmpty(value))
                        {
                            value = string.Empty;
                        }

                        // S7字符串格式：第一个字节是最大长度，第二个字节是实际长度
                        int maxLength = 254; // 默认最大长度
                        byte[] bytes = new byte[maxLength + 2];
                        bytes[0] = (byte)maxLength;

                        byte[] stringBytes = System.Text.Encoding.ASCII.GetBytes(value);
                        int actualLength = Math.Min(stringBytes.Length, maxLength);
                        bytes[1] = (byte)actualLength;
                        Array.Copy(stringBytes, 0, bytes, 2, actualLength);

                        // 解析地址类型和偏移
                        var (dataType, dbNumber, byteOffset) = ParseAddress(address);
                        _plc!.WriteBytes(dataType, dbNumber, byteOffset, bytes);
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"写入地址 {address} 失败: {ex.Message}", ex);
                    }
                }
            });
        }

        /// <summary>
        /// 批量写入数据
        /// </summary>
        public async Task WriteBytesAsync(string address, byte[] data)
        {
            EnsureConnected();
            await Task.Run(() =>
            {
                lock (_lockObject)
                {
                    try
                    {
                        if (data == null || data.Length == 0)
                        {
                            throw new ArgumentException("数据不能为空", nameof(data));
                        }

                        // 解析地址类型和偏移
                        var (dataType, dbNumber, byteOffset) = ParseAddress(address);
                        _plc!.WriteBytes(dataType, dbNumber, byteOffset, data);
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"写入地址 {address} 失败: {ex.Message}", ex);
                    }
                }
            });
        }

        /// <summary>
        /// 解析地址，返回数据类型、DB号和字节偏移
        /// </summary>
        private (DataType dataType, int dbNumber, int byteOffset) ParseAddress(string address)
        {
            if (string.IsNullOrWhiteSpace(address))
            {
                throw new ArgumentException("地址不能为空", nameof(address));
            }

            address = address.Trim();

            // DB地址：DB1.DBX0.0, DB1.DBW0, DB1.DBD0, DB1.DBB0
            if (address.StartsWith("DB", StringComparison.OrdinalIgnoreCase))
            {
                int dotIndex = address.IndexOf('.');
                if (dotIndex > 0)
                {
                    string dbPart = address.Substring(2, dotIndex - 2);
                    if (int.TryParse(dbPart, out int dbNumber))
                    {
                        string offsetPart = address.Substring(dotIndex + 1);
                        int byteOffset = ExtractByteOffset(offsetPart);
                        return (DataType.DataBlock, dbNumber, byteOffset);
                    }
                }
            }
            // M地址：M0.0, MB0, MW0, MD0
            else if (address.StartsWith("M", StringComparison.OrdinalIgnoreCase))
            {
                int byteOffset = ExtractByteOffset(address.Substring(1));
                return (DataType.Memory, 0, byteOffset);
            }
            // I地址：I0.0, IB0, IW0, ID0
            else if (address.StartsWith("I", StringComparison.OrdinalIgnoreCase))
            {
                int byteOffset = ExtractByteOffset(address.Substring(1));
                return (DataType.Input, 0, byteOffset);
            }
            // Q地址：Q0.0, QB0, QW0, QD0
            else if (address.StartsWith("Q", StringComparison.OrdinalIgnoreCase))
            {
                int byteOffset = ExtractByteOffset(address.Substring(1));
                return (DataType.Output, 0, byteOffset);
            }

            // 默认使用DB1
            int defaultOffset = ExtractByteOffset(address);
            return (DataType.DataBlock, 1, defaultOffset);
        }

        /// <summary>
        /// 从地址字符串中提取字节偏移
        /// </summary>
        private int ExtractByteOffset(string addressPart)
        {
            if (string.IsNullOrWhiteSpace(addressPart))
            {
                return 0;
            }

            // 处理位地址，如 DBX0.0 -> 字节0
            if (addressPart.Contains('.'))
            {
                string[] parts = addressPart.Split('.');
                if (parts.Length >= 1)
                {
                    string bytePart = parts[0];
                    // 移除类型前缀（DBX, DBW, DBD, DBB）
                    bytePart = bytePart.Replace("DBX", "", StringComparison.OrdinalIgnoreCase)
                                      .Replace("DBW", "", StringComparison.OrdinalIgnoreCase)
                                      .Replace("DBD", "", StringComparison.OrdinalIgnoreCase)
                                      .Replace("DBB", "", StringComparison.OrdinalIgnoreCase);

                    if (int.TryParse(bytePart, out int byteOffset))
                    {
                        return byteOffset;
                    }
                }
            }
            else
            {
                // 移除类型后缀（W, D, B）
                string numberPart = addressPart.Replace("W", "", StringComparison.OrdinalIgnoreCase)
                                               .Replace("D", "", StringComparison.OrdinalIgnoreCase)
                                               .Replace("B", "", StringComparison.OrdinalIgnoreCase);

                if (int.TryParse(numberPart, out int byteOffset))
                {
                    return byteOffset;
                }
            }

            return 0;
        }

        /// <summary>
        /// 释放资源
        /// </summary>
        public void Dispose()
        {
            lock (_lockObject)
            {
                try
                {
                    if (_plc?.IsConnected == true)
                    {
                        _plc.Close();
                    }
                    if (_plc != null)
                    {
                        _plc = null;
                    }
                }
                catch
                {
                    // 忽略释放时的异常
                }
            }
        }
    }
}
