using System.Net.Sockets;
using NModbus;

namespace PlcCommunication.Core
{
    /// <summary>
    /// Modbus TCP连接配置
    /// </summary>
    public class ModbusConnectionConfig
    {
        /// <summary>
        /// IP地址
        /// </summary>
        public string IpAddress { get; set; } = string.Empty;

        /// <summary>
        /// 端口号，默认502
        /// </summary>
        public int Port { get; set; } = 502;

        /// <summary>
        /// 从站地址（单元标识符），默认1
        /// </summary>
        public byte SlaveAddress { get; set; } = 1;

        /// <summary>
        /// 连接超时时间（毫秒），默认5000
        /// </summary>
        public int Timeout { get; set; } = 5000;
    }

    /// <summary>
    /// Modbus TCP通信客户端实现
    /// </summary>
    public class ModbusTcpClient : IPlcClient
    {
        private TcpClient? _tcpClient;
        private IModbusMaster? _modbusMaster;
        private readonly ModbusConnectionConfig _config;
        private readonly object _lockObject = new();
        private bool _isConnected;

        /// <summary>
        /// 是否已连接
        /// </summary>
        public bool IsConnected => _isConnected && _tcpClient?.Connected == true;

        /// <summary>
        /// 协议类型
        /// </summary>
        public ProtocolType Protocol => ProtocolType.ModbusTcp;

        /// <summary>
        /// 连接配置
        /// </summary>
        public ModbusConnectionConfig Config => _config;

        /// <summary>
        /// 构造函数
        /// </summary>
        /// <param name="config">连接配置</param>
        public ModbusTcpClient(ModbusConnectionConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
        }

        /// <summary>
        /// 连接到Modbus设备
        /// </summary>
        public async Task<bool> ConnectAsync()
        {
            return await Task.Run(() =>
            {
                try
                {
                    lock (_lockObject)
                    {
                        if (_isConnected && _tcpClient?.Connected == true)
                        {
                            return true;
                        }

                        // 关闭旧连接
                        CloseConnection();

                        // 创建TCP客户端
                        _tcpClient = new TcpClient();
                        _tcpClient.ReceiveTimeout = _config.Timeout;
                        _tcpClient.SendTimeout = _config.Timeout;

                        // 连接到设备
                        var connectTask = _tcpClient.ConnectAsync(_config.IpAddress, _config.Port);
                        if (!connectTask.Wait(_config.Timeout))
                        {
                            CloseConnection();
                            return false;
                        }

                        // 创建Modbus工厂和主站
                        var factory = new ModbusFactory();
                        _modbusMaster = factory.CreateMaster(_tcpClient);

                        _isConnected = true;
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"连接Modbus设备失败: {ex.Message}");
                    CloseConnection();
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
                    CloseConnection();
                }
            });
        }

        /// <summary>
        /// 关闭连接
        /// </summary>
        private void CloseConnection()
        {
            _isConnected = false;
            try
            {
                _modbusMaster?.Dispose();
                _tcpClient?.Close();
                _tcpClient?.Dispose();
            }
            catch
            {
                // 忽略关闭时的异常
            }
            finally
            {
                _modbusMaster = null;
                _tcpClient = null;
            }
        }

        /// <summary>
        /// 检测连接是否可用
        /// </summary>
        public async Task<bool> CheckConnectionAsync()
        {
            return await Task.Run(() =>
            {
                try
                {
                    lock (_lockObject)
                    {
                        if (!_isConnected || _tcpClient == null || !_tcpClient.Connected || _modbusMaster == null)
                        {
                            return false;
                        }

                        // 尝试读取一个保持寄存器来验证连接
                        try
                        {
                            _modbusMaster.ReadHoldingRegisters(_config.SlaveAddress, 0, 1);
                            return true;
                        }
                        catch
                        {
                            _isConnected = false;
                            return false;
                        }
                    }
                }
                catch
                {
                    return false;
                }
            });
        }

        /// <summary>
        /// 确保已连接
        /// </summary>
        private void EnsureConnected()
        {
            if (!_isConnected || _tcpClient == null || !_tcpClient.Connected || _modbusMaster == null)
            {
                throw new InvalidOperationException("Modbus设备未连接，请先调用ConnectAsync()方法连接设备");
            }
        }

        /// <summary>
        /// 解析Modbus地址
        /// 格式: [寄存器类型][地址]
        /// 例如: 0x0000 (线圈), 1x0000 (离散输入), 3x0000 (输入寄存器), 4x0000 或 40000 (保持寄存器)
        /// 或简单格式: 地址数字（默认保持寄存器）
        /// </summary>
        private (ModbusRegisterType registerType, ushort address) ParseAddress(string address)
        {
            if (string.IsNullOrWhiteSpace(address))
            {
                throw new ArgumentException("地址不能为空", nameof(address));
            }

            address = address.Trim().ToUpper();

            // 检查是否以寄存器类型前缀开始
            if (address.StartsWith("0X") || address.StartsWith("0:"))
            {
                // 线圈
                string addrPart = address.Substring(2);
                if (ushort.TryParse(addrPart, out ushort coilAddr))
                {
                    return (ModbusRegisterType.Coil, coilAddr);
                }
            }
            else if (address.StartsWith("1X") || address.StartsWith("1:"))
            {
                // 离散输入
                string addrPart = address.Substring(2);
                if (ushort.TryParse(addrPart, out ushort diAddr))
                {
                    return (ModbusRegisterType.DiscreteInput, diAddr);
                }
            }
            else if (address.StartsWith("3X") || address.StartsWith("3:"))
            {
                // 输入寄存器
                string addrPart = address.Substring(2);
                if (ushort.TryParse(addrPart, out ushort irAddr))
                {
                    return (ModbusRegisterType.InputRegister, irAddr);
                }
            }
            else if (address.StartsWith("4X") || address.StartsWith("4:"))
            {
                // 保持寄存器
                string addrPart = address.Substring(2);
                if (ushort.TryParse(addrPart, out ushort hrAddr))
                {
                    return (ModbusRegisterType.HoldingRegister, hrAddr);
                }
            }

            // 默认解析为保持寄存器
            // 支持格式: 40001 或纯数字
            if (address.StartsWith("4") && address.Length == 5)
            {
                // Modicon格式 40001-49999
                string addrPart = address.Substring(1);
                if (ushort.TryParse(addrPart, out ushort modiconAddr) && modiconAddr >= 1)
                {
                    return (ModbusRegisterType.HoldingRegister, (ushort)(modiconAddr - 1));
                }
            }
            else if (address.StartsWith("3") && address.Length == 5)
            {
                // Modicon格式 30001-39999
                string addrPart = address.Substring(1);
                if (ushort.TryParse(addrPart, out ushort modiconAddr) && modiconAddr >= 1)
                {
                    return (ModbusRegisterType.InputRegister, (ushort)(modiconAddr - 1));
                }
            }
            else if (address.StartsWith("1") && address.Length == 5)
            {
                // Modicon格式 10001-19999
                string addrPart = address.Substring(1);
                if (ushort.TryParse(addrPart, out ushort modiconAddr) && modiconAddr >= 1)
                {
                    return (ModbusRegisterType.DiscreteInput, (ushort)(modiconAddr - 1));
                }
            }
            else if (address.StartsWith("0") && address.Length == 5)
            {
                // Modicon格式 00001-09999
                string addrPart = address.Substring(1);
                if (ushort.TryParse(addrPart, out ushort modiconAddr) && modiconAddr >= 1)
                {
                    return (ModbusRegisterType.Coil, (ushort)(modiconAddr - 1));
                }
            }

            // 纯数字，默认为保持寄存器
            if (ushort.TryParse(address, out ushort numAddr))
            {
                return (ModbusRegisterType.HoldingRegister, numAddr);
            }

            throw new ArgumentException($"无法解析Modbus地址: {address}", nameof(address));
        }

        #region 批量读取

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
                        // 按寄存器类型分组
                        var groups = requestList
                            .Select(r => (Request: r, Parsed: ParseAddress(r.Address)))
                            .GroupBy(x => x.Parsed.registerType);

                        foreach (var typeGroup in groups)
                        {
                            var registerType = typeGroup.Key;
                            var items = typeGroup.ToList();

                            // 按地址排序
                            items = items.OrderBy(x => x.Parsed.address).ToList();

                            // 按连续地址分组（间隔超过10则分开）
                            var continuousGroups = GroupByContinuousAddress(items, 10);

                            foreach (var group in continuousGroups)
                            {
                                try
                                {
                                    ReadContinuousGroup(group, registerType, results);
                                }
                                catch (Exception ex)
                                {
                                    System.Diagnostics.Debug.WriteLine($"Modbus批量读取组失败: {ex.Message}");
                                    // 该组全部标记为null
                                    foreach (var item in group)
                                    {
                                        results[item.Request.Address] = null;
                                    }
                                }
                            }
                        }

                        return results;
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Modbus批量读取异常: {ex.Message}");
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
        /// 按连续地址分组
        /// </summary>
        private List<List<(VariableReadRequest Request, (ModbusRegisterType registerType, ushort address) Parsed)>>
            GroupByContinuousAddress(
                List<(VariableReadRequest Request, (ModbusRegisterType registerType, ushort address) Parsed)> items,
                int maxGap)
        {
            var groups = new List<List<(VariableReadRequest Request, (ModbusRegisterType registerType, ushort address) Parsed)>>();
            if (items.Count == 0) return groups;

            var currentGroup = new List<(VariableReadRequest Request, (ModbusRegisterType registerType, ushort address) Parsed)> { items[0] };

            for (int i = 1; i < items.Count; i++)
            {
                var prevAddr = items[i - 1].Parsed.address;
                var currAddr = items[i].Parsed.address;
                var prevSize = GetRegisterSize(items[i - 1].Request.DataType);

                // 如果地址连续或间隔在允许范围内
                if (currAddr - prevAddr <= maxGap + prevSize)
                {
                    currentGroup.Add(items[i]);
                }
                else
                {
                    groups.Add(currentGroup);
                    currentGroup = new List<(VariableReadRequest Request, (ModbusRegisterType registerType, ushort address) Parsed)> { items[i] };
                }
            }

            if (currentGroup.Count > 0)
                groups.Add(currentGroup);

            return groups;
        }

        /// <summary>
        /// 获取数据类型占用的寄存器数量
        /// </summary>
        private int GetRegisterSize(PlcDataType dataType)
        {
            return dataType switch
            {
                PlcDataType.Bit => 1,
                PlcDataType.Byte => 1,
                PlcDataType.Word => 1,
                PlcDataType.Int => 1,
                PlcDataType.DWord => 2,
                PlcDataType.DInt => 2,
                PlcDataType.Real => 2,
                _ => 1
            };
        }

        /// <summary>
        /// 读取连续地址组
        /// </summary>
        private void ReadContinuousGroup(
            List<(VariableReadRequest Request, (ModbusRegisterType registerType, ushort address) Parsed)> group,
            ModbusRegisterType registerType,
            Dictionary<string, object?> results)
        {
            if (group.Count == 0) return;

            var startAddr = group.Min(x => x.Parsed.address);
            var lastItem = group.OrderByDescending(x => x.Parsed.address).First();
            var endAddr = lastItem.Parsed.address + GetRegisterSize(lastItem.Request.DataType) - 1;
            var count = endAddr - startAddr + 1;

            // Modbus 单次最多读取 125 个寄存器
            const int maxRegisters = 125;
            if (count > maxRegisters)
            {
                // 分批处理
                var batches = SplitGroupIntoBatches(group, maxRegisters);
                foreach (var batch in batches)
                {
                    ReadContinuousGroup(batch, registerType, results);
                }
                return;
            }

            // 根据寄存器类型读取
            switch (registerType)
            {
                case ModbusRegisterType.Coil:
                    ReadCoilGroup(group, startAddr, (ushort)count, results);
                    break;
                case ModbusRegisterType.DiscreteInput:
                    ReadDiscreteInputGroup(group, startAddr, (ushort)count, results);
                    break;
                case ModbusRegisterType.HoldingRegister:
                    ReadHoldingRegisterGroup(group, startAddr, (ushort)count, results);
                    break;
                case ModbusRegisterType.InputRegister:
                    ReadInputRegisterGroup(group, startAddr, (ushort)count, results);
                    break;
            }
        }

        /// <summary>
        /// 将组拆分为多个批次
        /// </summary>
        private List<List<(VariableReadRequest Request, (ModbusRegisterType registerType, ushort address) Parsed)>>
            SplitGroupIntoBatches(
                List<(VariableReadRequest Request, (ModbusRegisterType registerType, ushort address) Parsed)> group,
                int maxRegisters)
        {
            var batches = new List<List<(VariableReadRequest Request, (ModbusRegisterType registerType, ushort address) Parsed)>>();
            var currentBatch = new List<(VariableReadRequest Request, (ModbusRegisterType registerType, ushort address) Parsed)>();
            ushort batchStartAddr = group[0].Parsed.address;

            foreach (var item in group)
            {
                var itemEndAddr = item.Parsed.address + GetRegisterSize(item.Request.DataType);
                if (itemEndAddr - batchStartAddr > maxRegisters && currentBatch.Count > 0)
                {
                    batches.Add(currentBatch);
                    currentBatch = new List<(VariableReadRequest Request, (ModbusRegisterType registerType, ushort address) Parsed)>();
                    batchStartAddr = item.Parsed.address;
                }
                currentBatch.Add(item);
            }

            if (currentBatch.Count > 0)
                batches.Add(currentBatch);

            return batches;
        }

        /// <summary>
        /// 读取线圈组
        /// </summary>
        private void ReadCoilGroup(
            List<(VariableReadRequest Request, (ModbusRegisterType registerType, ushort address) Parsed)> group,
            ushort startAddr, ushort count,
            Dictionary<string, object?> results)
        {
            var coils = _modbusMaster!.ReadCoils(_config.SlaveAddress, startAddr, count);
            foreach (var item in group)
            {
                var offset = item.Parsed.address - startAddr;
                results[item.Request.Address] = coils[offset];
            }
        }

        /// <summary>
        /// 读取离散输入组
        /// </summary>
        private void ReadDiscreteInputGroup(
            List<(VariableReadRequest Request, (ModbusRegisterType registerType, ushort address) Parsed)> group,
            ushort startAddr, ushort count,
            Dictionary<string, object?> results)
        {
            var inputs = _modbusMaster!.ReadInputs(_config.SlaveAddress, startAddr, count);
            foreach (var item in group)
            {
                var offset = item.Parsed.address - startAddr;
                results[item.Request.Address] = inputs[offset];
            }
        }

        /// <summary>
        /// 读取保持寄存器组
        /// </summary>
        private void ReadHoldingRegisterGroup(
            List<(VariableReadRequest Request, (ModbusRegisterType registerType, ushort address) Parsed)> group,
            ushort startAddr, ushort count,
            Dictionary<string, object?> results)
        {
            var registers = _modbusMaster!.ReadHoldingRegisters(_config.SlaveAddress, startAddr, count);
            ExtractValuesFromRegisters(group, startAddr, registers, results);
        }

        /// <summary>
        /// 读取输入寄存器组
        /// </summary>
        private void ReadInputRegisterGroup(
            List<(VariableReadRequest Request, (ModbusRegisterType registerType, ushort address) Parsed)> group,
            ushort startAddr, ushort count,
            Dictionary<string, object?> results)
        {
            var registers = _modbusMaster!.ReadInputRegisters(_config.SlaveAddress, startAddr, count);
            ExtractValuesFromRegisters(group, startAddr, registers, results);
        }

        /// <summary>
        /// 从寄存器数组中提取各变量的值
        /// </summary>
        private void ExtractValuesFromRegisters(
            List<(VariableReadRequest Request, (ModbusRegisterType registerType, ushort address) Parsed)> group,
            ushort startAddr,
            ushort[] registers,
            Dictionary<string, object?> results)
        {
            foreach (var item in group)
            {
                var offset = item.Parsed.address - startAddr;
                try
                {
                    object? value = item.Request.DataType switch
                    {
                        PlcDataType.Bit => registers[offset] != 0,
                        PlcDataType.Byte => (byte)(registers[offset] & 0xFF),
                        PlcDataType.Word => registers[offset],
                        PlcDataType.Int => (short)registers[offset],
                        PlcDataType.DWord => ((uint)registers[offset] << 16) | registers[offset + 1],
                        PlcDataType.DInt => (int)(((uint)registers[offset] << 16) | registers[offset + 1]),
                        PlcDataType.Real => ConvertRegistersToFloat(registers, offset),
                        _ => registers[offset]
                    };
                    results[item.Request.Address] = value;
                }
                catch
                {
                    results[item.Request.Address] = null;
                }
            }
        }

        /// <summary>
        /// 将两个寄存器转换为浮点数
        /// </summary>
        private float ConvertRegistersToFloat(ushort[] registers, int offset)
        {
            byte[] bytes = new byte[4];
            bytes[0] = (byte)(registers[offset + 1] & 0xFF);
            bytes[1] = (byte)(registers[offset + 1] >> 8);
            bytes[2] = (byte)(registers[offset] & 0xFF);
            bytes[3] = (byte)(registers[offset] >> 8);
            return BitConverter.ToSingle(bytes, 0);
        }

        #endregion

        #region 读取方法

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
                        var (registerType, addr) = ParseAddress(address);

                        switch (registerType)
                        {
                            case ModbusRegisterType.Coil:
                                var coils = _modbusMaster!.ReadCoils(_config.SlaveAddress, addr, 1);
                                return coils[0];

                            case ModbusRegisterType.DiscreteInput:
                                var inputs = _modbusMaster!.ReadInputs(_config.SlaveAddress, addr, 1);
                                return inputs[0];

                            case ModbusRegisterType.HoldingRegister:
                                var holdingRegs = _modbusMaster!.ReadHoldingRegisters(_config.SlaveAddress, addr, 1);
                                return holdingRegs[0] != 0;

                            case ModbusRegisterType.InputRegister:
                                var inputRegs = _modbusMaster!.ReadInputRegisters(_config.SlaveAddress, addr, 1);
                                return inputRegs[0] != 0;

                            default:
                                throw new ArgumentException($"不支持的寄存器类型: {registerType}");
                        }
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
                        var (registerType, addr) = ParseAddress(address);
                        ushort[] registers;

                        switch (registerType)
                        {
                            case ModbusRegisterType.HoldingRegister:
                                registers = _modbusMaster!.ReadHoldingRegisters(_config.SlaveAddress, addr, 1);
                                break;

                            case ModbusRegisterType.InputRegister:
                                registers = _modbusMaster!.ReadInputRegisters(_config.SlaveAddress, addr, 1);
                                break;

                            default:
                                throw new ArgumentException($"不支持从 {registerType} 读取字节");
                        }

                        return (byte)(registers[0] & 0xFF);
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
                        var (registerType, addr) = ParseAddress(address);
                        ushort[] registers;

                        switch (registerType)
                        {
                            case ModbusRegisterType.HoldingRegister:
                                registers = _modbusMaster!.ReadHoldingRegisters(_config.SlaveAddress, addr, 1);
                                break;

                            case ModbusRegisterType.InputRegister:
                                registers = _modbusMaster!.ReadInputRegisters(_config.SlaveAddress, addr, 1);
                                break;

                            default:
                                throw new ArgumentException($"不支持从 {registerType} 读取字");
                        }

                        return registers[0];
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
                        var (registerType, addr) = ParseAddress(address);
                        ushort[] registers;

                        switch (registerType)
                        {
                            case ModbusRegisterType.HoldingRegister:
                                registers = _modbusMaster!.ReadHoldingRegisters(_config.SlaveAddress, addr, 2);
                                break;

                            case ModbusRegisterType.InputRegister:
                                registers = _modbusMaster!.ReadInputRegisters(_config.SlaveAddress, addr, 2);
                                break;

                            default:
                                throw new ArgumentException($"不支持从 {registerType} 读取双字");
                        }

                        // 大端字节序: 高位在前
                        return ((uint)registers[0] << 16) | registers[1];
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
                        var (registerType, addr) = ParseAddress(address);
                        ushort[] registers;

                        switch (registerType)
                        {
                            case ModbusRegisterType.HoldingRegister:
                                registers = _modbusMaster!.ReadHoldingRegisters(_config.SlaveAddress, addr, 1);
                                break;

                            case ModbusRegisterType.InputRegister:
                                registers = _modbusMaster!.ReadInputRegisters(_config.SlaveAddress, addr, 1);
                                break;

                            default:
                                throw new ArgumentException($"不支持从 {registerType} 读取整数");
                        }

                        return (short)registers[0];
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
                        var (registerType, addr) = ParseAddress(address);
                        ushort[] registers;

                        switch (registerType)
                        {
                            case ModbusRegisterType.HoldingRegister:
                                registers = _modbusMaster!.ReadHoldingRegisters(_config.SlaveAddress, addr, 2);
                                break;

                            case ModbusRegisterType.InputRegister:
                                registers = _modbusMaster!.ReadInputRegisters(_config.SlaveAddress, addr, 2);
                                break;

                            default:
                                throw new ArgumentException($"不支持从 {registerType} 读取双整数");
                        }

                        // 大端字节序: 高位在前
                        return (int)(((uint)registers[0] << 16) | registers[1]);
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
                        var (registerType, addr) = ParseAddress(address);
                        ushort[] registers;

                        switch (registerType)
                        {
                            case ModbusRegisterType.HoldingRegister:
                                registers = _modbusMaster!.ReadHoldingRegisters(_config.SlaveAddress, addr, 2);
                                break;

                            case ModbusRegisterType.InputRegister:
                                registers = _modbusMaster!.ReadInputRegisters(_config.SlaveAddress, addr, 2);
                                break;

                            default:
                                throw new ArgumentException($"不支持从 {registerType} 读取实数");
                        }

                        // 将两个16位寄存器转换为float（大端字节序）
                        byte[] bytes = new byte[4];
                        bytes[0] = (byte)(registers[1] & 0xFF);
                        bytes[1] = (byte)(registers[1] >> 8);
                        bytes[2] = (byte)(registers[0] & 0xFF);
                        bytes[3] = (byte)(registers[0] >> 8);

                        return BitConverter.ToSingle(bytes, 0);
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"读取地址 {address} 失败: {ex.Message}", ex);
                    }
                }
            });
        }

        #endregion

        #region 写入方法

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
                        var (registerType, addr) = ParseAddress(address);

                        switch (registerType)
                        {
                            case ModbusRegisterType.Coil:
                                _modbusMaster!.WriteSingleCoil(_config.SlaveAddress, addr, value);
                                break;

                            case ModbusRegisterType.HoldingRegister:
                                _modbusMaster!.WriteSingleRegister(_config.SlaveAddress, addr, (ushort)(value ? 1 : 0));
                                break;

                            default:
                                throw new ArgumentException($"不支持向 {registerType} 写入位");
                        }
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
                        var (registerType, addr) = ParseAddress(address);

                        if (registerType != ModbusRegisterType.HoldingRegister)
                        {
                            throw new ArgumentException($"不支持向 {registerType} 写入字节");
                        }

                        _modbusMaster!.WriteSingleRegister(_config.SlaveAddress, addr, value);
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
                        var (registerType, addr) = ParseAddress(address);

                        if (registerType != ModbusRegisterType.HoldingRegister)
                        {
                            throw new ArgumentException($"不支持向 {registerType} 写入字");
                        }

                        _modbusMaster!.WriteSingleRegister(_config.SlaveAddress, addr, value);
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
                        var (registerType, addr) = ParseAddress(address);

                        if (registerType != ModbusRegisterType.HoldingRegister)
                        {
                            throw new ArgumentException($"不支持向 {registerType} 写入双字");
                        }

                        // 大端字节序: 高位在前
                        ushort[] registers = new ushort[2];
                        registers[0] = (ushort)(value >> 16);
                        registers[1] = (ushort)(value & 0xFFFF);

                        _modbusMaster!.WriteMultipleRegisters(_config.SlaveAddress, addr, registers);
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
                        var (registerType, addr) = ParseAddress(address);

                        if (registerType != ModbusRegisterType.HoldingRegister)
                        {
                            throw new ArgumentException($"不支持向 {registerType} 写入整数");
                        }

                        _modbusMaster!.WriteSingleRegister(_config.SlaveAddress, addr, (ushort)value);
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
                        var (registerType, addr) = ParseAddress(address);

                        if (registerType != ModbusRegisterType.HoldingRegister)
                        {
                            throw new ArgumentException($"不支持向 {registerType} 写入双整数");
                        }

                        // 大端字节序: 高位在前
                        ushort[] registers = new ushort[2];
                        registers[0] = (ushort)((uint)value >> 16);
                        registers[1] = (ushort)(value & 0xFFFF);

                        _modbusMaster!.WriteMultipleRegisters(_config.SlaveAddress, addr, registers);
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
                        var (registerType, addr) = ParseAddress(address);

                        if (registerType != ModbusRegisterType.HoldingRegister)
                        {
                            throw new ArgumentException($"不支持向 {registerType} 写入实数");
                        }

                        // 将float转换为两个16位寄存器（大端字节序）
                        byte[] bytes = BitConverter.GetBytes(value);
                        ushort[] registers = new ushort[2];
                        registers[0] = (ushort)((bytes[3] << 8) | bytes[2]);
                        registers[1] = (ushort)((bytes[1] << 8) | bytes[0]);

                        _modbusMaster!.WriteMultipleRegisters(_config.SlaveAddress, addr, registers);
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"写入地址 {address} 失败: {ex.Message}", ex);
                    }
                }
            });
        }

        #endregion

        /// <summary>
        /// 释放资源
        /// </summary>
        public void Dispose()
        {
            lock (_lockObject)
            {
                CloseConnection();
            }
        }
    }
}
