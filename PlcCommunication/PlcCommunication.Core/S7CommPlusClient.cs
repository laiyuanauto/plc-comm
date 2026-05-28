using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using S7CommPlusDriver;

namespace PlcCommunication.Core
{
    /// <summary>
    /// IPlcClient wrapper for S7CommPlusDriver.
    /// </summary>
    public sealed class S7CommPlusClient : IPlcClient
    {
        private const int OperationTimeoutMs = 8000;
        private const int EstimatedTagsPerRequest = 20;
        private const int EstimatedRequestMs = 50;
        private const int TimeoutReserveMs = 2000;
        private const int DisconnectTimeoutMs = 5000;

        private readonly PlcConnectionConfig _config;
        private readonly SemaphoreSlim _connectLock = new(1, 1);
        private readonly SemaphoreSlim _readLock = new(1, 1);
        private readonly SemaphoreSlim _writeLock = new(1, 1);
        private readonly object _symbolResolveLock = new();
        private readonly ConcurrentDictionary<string, ResolvedAddress> _addressCache = new(StringComparer.OrdinalIgnoreCase);

        private S7CommPlusConnectionPool? _pool;
        private S7CommPlusConnection? _symbolConn;
        private volatile bool _isConnected;
        private int _connectAttemptVersion;

        public S7CommPlusClient(PlcConnectionConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
        }

        public bool IsConnected => _isConnected && _pool != null && _pool.IsConnected && _symbolConn != null;

        public ProtocolType Protocol => ProtocolType.S7COMM;

        public PlcConnectionConfig Config => _config;

        public async Task<bool> ConnectAsync()
        {
            await _connectLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (IsConnected)
                {
                    return true;
                }

                await DisconnectInternalAsync(clearCache: false).ConfigureAwait(false);

                int poolSize = NormalizePoolSize(_config.S7CommPlusPoolSize);
                int attemptVersion = Interlocked.Increment(ref _connectAttemptVersion);
                int timeoutMs = CalculateConnectTimeoutMs(poolSize);

                return await RunWithTimeout(
                    () => ConnectCore(poolSize, attemptVersion),
                    timeoutMs,
                    () =>
                    {
                        Interlocked.Increment(ref _connectAttemptVersion);
                        MarkConnectionLost();
                    }).ConfigureAwait(false);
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

        public Task DisconnectAsync()
        {
            return DisconnectInternalAsync(clearCache: true);
        }

        public Task<bool> CheckConnectionAsync()
        {
            return Task.FromResult(IsConnected);
        }

        public async Task<bool> ReadBoolAsync(string address)
        {
            var value = await ReadValueAsync(address, PlcDataType.Bit).ConfigureAwait(false);
            return Convert.ToBoolean(value, CultureInfo.InvariantCulture);
        }

        public async Task<byte> ReadByteAsync(string address)
        {
            var value = await ReadValueAsync(address, PlcDataType.Byte).ConfigureAwait(false);
            return Convert.ToByte(value, CultureInfo.InvariantCulture);
        }

        public async Task<ushort> ReadWordAsync(string address)
        {
            var value = await ReadValueAsync(address, PlcDataType.Word).ConfigureAwait(false);
            return Convert.ToUInt16(value, CultureInfo.InvariantCulture);
        }

        public async Task<uint> ReadDWordAsync(string address)
        {
            var value = await ReadValueAsync(address, PlcDataType.DWord).ConfigureAwait(false);
            return Convert.ToUInt32(value, CultureInfo.InvariantCulture);
        }

        public async Task<short> ReadIntAsync(string address)
        {
            var value = await ReadValueAsync(address, PlcDataType.Int).ConfigureAwait(false);
            return Convert.ToInt16(value, CultureInfo.InvariantCulture);
        }

        public async Task<int> ReadDIntAsync(string address)
        {
            var value = await ReadValueAsync(address, PlcDataType.DInt).ConfigureAwait(false);
            return Convert.ToInt32(value, CultureInfo.InvariantCulture);
        }

        public async Task<float> ReadRealAsync(string address)
        {
            var value = await ReadValueAsync(address, PlcDataType.Real).ConfigureAwait(false);
            return Convert.ToSingle(value, CultureInfo.InvariantCulture);
        }

        public Task WriteBoolAsync(string address, bool value)
        {
            return WriteValueAsync(address, value, PlcDataType.Bit);
        }

        public Task WriteByteAsync(string address, byte value)
        {
            return WriteValueAsync(address, value, PlcDataType.Byte);
        }

        public Task WriteWordAsync(string address, ushort value)
        {
            return WriteValueAsync(address, value, PlcDataType.Word);
        }

        public Task WriteDWordAsync(string address, uint value)
        {
            return WriteValueAsync(address, value, PlcDataType.DWord);
        }

        public Task WriteIntAsync(string address, short value)
        {
            return WriteValueAsync(address, value, PlcDataType.Int);
        }

        public Task WriteDIntAsync(string address, int value)
        {
            return WriteValueAsync(address, value, PlcDataType.DInt);
        }

        public Task WriteRealAsync(string address, float value)
        {
            return WriteValueAsync(address, value, PlcDataType.Real);
        }

        public async Task<Dictionary<string, object?>> ReadBatchAsync(IEnumerable<VariableReadRequest> requests)
        {
            var requestList = requests?.ToList() ?? new List<VariableReadRequest>();
            var emptyResults = CreateNullResults(requestList);

            if (requestList.Count == 0 || !IsConnected)
            {
                return emptyResults;
            }

            int timeoutMs = CalculateBatchTimeoutMs(requestList.Count);
            if (!await _readLock.WaitAsync(timeoutMs).ConfigureAwait(false))
            {
                return emptyResults;
            }

            try
            {
                var pool = _pool;
                if (pool == null || !pool.IsConnected)
                {
                    return emptyResults;
                }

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

        private async Task<object> ReadValueAsync(string address, PlcDataType dataType)
        {
            var values = await ReadBatchAsync(new[] { new VariableReadRequest(address, dataType) }).ConfigureAwait(false);
            if (values.TryGetValue(address, out var value) && value != null)
            {
                return value;
            }

            throw new InvalidOperationException($"S7COMM read failed: {address}");
        }

        private async Task WriteValueAsync(string address, object value, PlcDataType dataType)
        {
            if (!IsConnected)
            {
                throw new InvalidOperationException("S7COMM PLC is not connected.");
            }

            int timeoutMs = Math.Max(OperationTimeoutMs, _config.Timeout);
            if (!await _writeLock.WaitAsync(timeoutMs).ConfigureAwait(false))
            {
                throw new TimeoutException("S7COMM write lock timeout.");
            }

            try
            {
                var pool = _pool;
                if (pool == null || !pool.IsConnected)
                {
                    throw new InvalidOperationException("S7COMM PLC is not connected.");
                }

                await RunWithTimeout(() =>
                {
                    var resolved = ResolveAddress(address);
                    var writeValue = CreateWriteValue(value, dataType, resolved.Softdatatype);
                    int result = pool.WriteValues(
                        new List<ItemAddress> { resolved.Address },
                        new List<PValue> { writeValue },
                        out var errors);

                    if (result != 0)
                    {
                        MarkConnectionLost();
                        throw new InvalidOperationException($"S7COMM pool WriteValues failed: {result}");
                    }

                    if (errors.Count > 0 && errors[0] != 0)
                    {
                        throw new InvalidOperationException($"S7COMM write item failed: {errors[0]}");
                    }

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

        private bool ConnectCore(int poolSize, int attemptVersion)
        {
            S7CommPlusConnection? symbolConn = null;
            S7CommPlusConnectionPool? pool = null;

            try
            {
                symbolConn = new S7CommPlusConnection();
                int symbolResult = symbolConn.Connect(_config.IpAddress, _config.Password, _config.UserName, _config.Timeout);
                if (symbolResult != 0)
                {
                    return false;
                }

                pool = new S7CommPlusConnectionPool(poolSize);
                int poolResult = pool.Connect(_config.IpAddress, _config.Password, _config.UserName, _config.Timeout);
                if (poolResult != 0)
                {
                    return false;
                }

                if (attemptVersion != Volatile.Read(ref _connectAttemptVersion))
                {
                    return false;
                }

                _symbolConn = symbolConn;
                _pool = pool;
                _isConnected = true;

                symbolConn = null;
                pool = null;
                return true;
            }
            finally
            {
                SafeDisconnect(symbolConn);
                SafeDispose(pool);
            }
        }

        private Dictionary<string, object?> ReadBatchCorePooled(S7CommPlusConnectionPool pool, List<VariableReadRequest> requestList)
        {
            var results = CreateNullResults(requestList);
            var resolvedItems = new List<(VariableReadRequest Request, ResolvedAddress Resolved)>(requestList.Count);

            foreach (var request in requestList)
            {
                try
                {
                    resolvedItems.Add((request, ResolveAddress(request.Address)));
                }
                catch
                {
                    results[request.Address] = null;
                }
            }

            if (resolvedItems.Count == 0)
            {
                return results;
            }

            int readResult = pool.ReadValues(
                resolvedItems.Select(x => x.Resolved.Address).ToList(),
                out var values,
                out var errors);

            if (readResult != 0)
            {
                MarkConnectionLost();
                throw new InvalidOperationException($"S7COMM pool ReadValues failed: {readResult}");
            }

            values ??= new List<object>();
            errors ??= new List<ulong>();
            for (int i = 0; i < resolvedItems.Count; i++)
            {
                var request = resolvedItems[i].Request;
                if (i < errors.Count && errors[i] == 0 && i < values.Count && values[i] != null)
                {
                    results[request.Address] = ConvertPValue(values[i], request.DataType);
                }
                else
                {
                    results[request.Address] = null;
                }
            }

            return results;
        }

        private ResolvedAddress ResolveAddress(string address)
        {
            var key = NormalizeAddress(address);
            if (_addressCache.TryGetValue(key, out var cached))
            {
                return cached;
            }

            if (LooksLikeAccessSequence(key))
            {
                var rawAddress = new ResolvedAddress(new ItemAddress(NormalizeAccessSequence(key)), null);
                _addressCache[key] = rawAddress;
                return rawAddress;
            }

            lock (_symbolResolveLock)
            {
                if (_addressCache.TryGetValue(key, out cached))
                {
                    return cached;
                }

                var symbolConn = _symbolConn ?? throw new InvalidOperationException("S7COMM symbol connection is not connected.");
                var tag = symbolConn.getPlcTagBySymbol(key);
                if (tag == null && key.Contains('"'))
                {
                    tag = symbolConn.getPlcTagBySymbol(key.Replace("\"", string.Empty));
                }

                if (tag == null)
                {
                    throw new ArgumentException($"S7COMM symbol not found: {address}", nameof(address));
                }

                var resolved = new ResolvedAddress(tag.Address, tag.Datatype);
                _addressCache[key] = resolved;
                return resolved;
            }
        }

        private static string NormalizeAddress(string address)
        {
            if (string.IsNullOrWhiteSpace(address))
            {
                throw new ArgumentException("Address cannot be empty.", nameof(address));
            }

            return address.Trim();
        }

        private static bool LooksLikeAccessSequence(string address)
        {
            var parts = address.Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                return false;
            }

            foreach (var part in parts)
            {
                var token = part.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? part[2..] : part;
                if (token.Length == 0 || !uint.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
                {
                    return false;
                }
            }

            return true;
        }

        private static string NormalizeAccessSequence(string address)
        {
            return string.Join(
                ".",
                address.Split('.', StringSplitOptions.RemoveEmptyEntries)
                    .Select(part => part.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? part[2..] : part));
        }

        private int CalculateBatchTimeoutMs(int requestCount)
        {
            int poolSize = Math.Max(1, _pool?.PoolSize ?? NormalizePoolSize(_config.S7CommPlusPoolSize));
            int estimatedRequests = (int)Math.Ceiling(requestCount / (double)EstimatedTagsPerRequest);
            int estimatedMs = (int)Math.Ceiling(estimatedRequests / (double)poolSize) * EstimatedRequestMs + TimeoutReserveMs;
            return Math.Max(OperationTimeoutMs, estimatedMs);
        }

        private int CalculateConnectTimeoutMs(int poolSize)
        {
            int perConnectionTimeout = Math.Max(1000, _config.Timeout);
            return Math.Max(OperationTimeoutMs, (poolSize + 1) * perConnectionTimeout + TimeoutReserveMs);
        }

        private static int NormalizePoolSize(int poolSize)
        {
            return Math.Clamp(poolSize <= 0 ? 4 : poolSize, 1, 32);
        }

        private static object? ConvertPValue(object value, PlcDataType targetType)
        {
            object? raw = value switch
            {
                ValueBool v => v.GetValue(),
                ValueUSInt v => v.GetValue(),
                ValueByte v => v.GetValue(),
                ValueUInt v => v.GetValue(),
                ValueWord v => v.GetValue(),
                ValueUDInt v => v.GetValue(),
                ValueDWord v => v.GetValue(),
                ValueSInt v => v.GetValue(),
                ValueInt v => v.GetValue(),
                ValueDInt v => v.GetValue(),
                ValueReal v => v.GetValue(),
                ValueWString v => v.GetValue(),
                ValueUSIntArray v => targetType == PlcDataType.String ? DecodeS7String(v.GetValue()) : v.GetValue(),
                ValueByteArray v => targetType == PlcDataType.String ? DecodeS7String(v.GetValue()) : v.GetValue(),
                _ => value
            };

            if (raw == null)
            {
                return null;
            }

            try
            {
                return targetType switch
                {
                    PlcDataType.Bit => Convert.ToBoolean(raw, CultureInfo.InvariantCulture),
                    PlcDataType.Byte => Convert.ToByte(raw, CultureInfo.InvariantCulture),
                    PlcDataType.Word => Convert.ToUInt16(raw, CultureInfo.InvariantCulture),
                    PlcDataType.DWord => Convert.ToUInt32(raw, CultureInfo.InvariantCulture),
                    PlcDataType.Int => Convert.ToInt16(raw, CultureInfo.InvariantCulture),
                    PlcDataType.DInt => Convert.ToInt32(raw, CultureInfo.InvariantCulture),
                    PlcDataType.Real => Convert.ToSingle(raw, CultureInfo.InvariantCulture),
                    PlcDataType.String => raw.ToString(),
                    _ => raw
                };
            }
            catch
            {
                return raw;
            }
        }

        private static PValue CreateWriteValue(object value, PlcDataType dataType, uint? softdatatype)
        {
            if (softdatatype.HasValue)
            {
                switch (softdatatype.Value)
                {
                    case Softdatatype.S7COMMP_SOFTDATATYPE_BOOL:
                    case Softdatatype.S7COMMP_SOFTDATATYPE_BBOOL:
                        return new ValueBool(Convert.ToBoolean(value, CultureInfo.InvariantCulture));
                    case Softdatatype.S7COMMP_SOFTDATATYPE_BYTE:
                        return new ValueByte(Convert.ToByte(value, CultureInfo.InvariantCulture));
                    case Softdatatype.S7COMMP_SOFTDATATYPE_USINT:
                        return new ValueUSInt(Convert.ToByte(value, CultureInfo.InvariantCulture));
                    case Softdatatype.S7COMMP_SOFTDATATYPE_SINT:
                        return new ValueSInt(Convert.ToSByte(value, CultureInfo.InvariantCulture));
                    case Softdatatype.S7COMMP_SOFTDATATYPE_WORD:
                        return new ValueWord(Convert.ToUInt16(value, CultureInfo.InvariantCulture));
                    case Softdatatype.S7COMMP_SOFTDATATYPE_UINT:
                        return new ValueUInt(Convert.ToUInt16(value, CultureInfo.InvariantCulture));
                    case Softdatatype.S7COMMP_SOFTDATATYPE_DWORD:
                        return new ValueDWord(Convert.ToUInt32(value, CultureInfo.InvariantCulture));
                    case Softdatatype.S7COMMP_SOFTDATATYPE_UDINT:
                        return new ValueUDInt(Convert.ToUInt32(value, CultureInfo.InvariantCulture));
                    case Softdatatype.S7COMMP_SOFTDATATYPE_INT:
                        return new ValueInt(Convert.ToInt16(value, CultureInfo.InvariantCulture));
                    case Softdatatype.S7COMMP_SOFTDATATYPE_DINT:
                        return new ValueDInt(Convert.ToInt32(value, CultureInfo.InvariantCulture));
                    case Softdatatype.S7COMMP_SOFTDATATYPE_REAL:
                        return new ValueReal(Convert.ToSingle(value, CultureInfo.InvariantCulture));
                    case Softdatatype.S7COMMP_SOFTDATATYPE_STRING:
                        return new ValueUSIntArray(EncodeS7String(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty));
                    case Softdatatype.S7COMMP_SOFTDATATYPE_WSTRING:
                        return new ValueWString(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
                }
            }

            return dataType switch
            {
                PlcDataType.Bit => new ValueBool(Convert.ToBoolean(value, CultureInfo.InvariantCulture)),
                PlcDataType.Byte => new ValueByte(Convert.ToByte(value, CultureInfo.InvariantCulture)),
                PlcDataType.Word => new ValueWord(Convert.ToUInt16(value, CultureInfo.InvariantCulture)),
                PlcDataType.DWord => new ValueDWord(Convert.ToUInt32(value, CultureInfo.InvariantCulture)),
                PlcDataType.Int => new ValueInt(Convert.ToInt16(value, CultureInfo.InvariantCulture)),
                PlcDataType.DInt => new ValueDInt(Convert.ToInt32(value, CultureInfo.InvariantCulture)),
                PlcDataType.Real => new ValueReal(Convert.ToSingle(value, CultureInfo.InvariantCulture)),
                PlcDataType.String => new ValueWString(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty),
                _ => new ValueByte(Convert.ToByte(value, CultureInfo.InvariantCulture))
            };
        }

        private static string DecodeS7String(byte[] bytes)
        {
            if (bytes.Length >= 2 && bytes[1] <= bytes.Length - 2)
            {
                return Encoding.ASCII.GetString(bytes, 2, bytes[1]);
            }

            return Encoding.ASCII.GetString(bytes).TrimEnd('\0');
        }

        private static byte[] EncodeS7String(string value)
        {
            var raw = Encoding.ASCII.GetBytes(value);
            int length = Math.Min(raw.Length, 254);
            var bytes = new byte[length + 2];
            bytes[0] = 254;
            bytes[1] = (byte)length;
            Array.Copy(raw, 0, bytes, 2, length);
            return bytes;
        }

        private static Dictionary<string, object?> CreateNullResults(IEnumerable<VariableReadRequest> requests)
        {
            var results = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var request in requests)
            {
                results[request.Address] = null;
            }

            return results;
        }

        private async Task DisconnectInternalAsync(bool clearCache)
        {
            Interlocked.Increment(ref _connectAttemptVersion);
            _isConnected = false;
            if (clearCache)
            {
                _addressCache.Clear();
            }

            var pool = Interlocked.Exchange(ref _pool, null);
            var symbolConn = Interlocked.Exchange(ref _symbolConn, null);

            if (pool == null && symbolConn == null)
            {
                return;
            }

            var disconnectTask = Task.Run(() =>
            {
                SafeDispose(pool);
                SafeDisconnect(symbolConn);
            });

            try
            {
                await disconnectTask.WaitAsync(TimeSpan.FromMilliseconds(DisconnectTimeoutMs)).ConfigureAwait(false);
            }
            catch
            {
                // A blocked TLS close should not block the UI or reconnect loop.
            }
        }

        private void MarkConnectionLost()
        {
            _ = DisconnectInternalAsync(clearCache: false);
        }

        private static void SafeDisconnect(S7CommPlusConnection? conn)
        {
            try
            {
                conn?.Disconnect();
            }
            catch
            {
                // Best-effort cleanup.
            }
        }

        private static void SafeDispose(S7CommPlusConnectionPool? pool)
        {
            try
            {
                pool?.Dispose();
            }
            catch
            {
                // Best-effort cleanup.
            }
        }

        private static async Task<T> RunWithTimeout<T>(Func<T> operation, int timeoutMs, Action? onTimeout)
        {
            var task = Task.Run(operation);
            var completed = await Task.WhenAny(task, Task.Delay(timeoutMs)).ConfigureAwait(false);
            if (!ReferenceEquals(completed, task))
            {
                onTimeout?.Invoke();
                throw new TimeoutException($"S7COMM operation timed out after {timeoutMs} ms.");
            }

            return await task.ConfigureAwait(false);
        }

        public void Dispose()
        {
            try
            {
                DisconnectAsync().GetAwaiter().GetResult();
            }
            catch
            {
                // Ignore dispose errors.
            }

            _connectLock.Dispose();
            _readLock.Dispose();
            _writeLock.Dispose();
        }

        private sealed record ResolvedAddress(ItemAddress Address, uint? Softdatatype);
    }
}
