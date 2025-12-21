using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using PlcDataReceiver.Models;

namespace PlcDataReceiver.Services
{
    /// <summary>
    /// PLC数据接收客户端
    /// </summary>
    public class PlcDataClient : IDisposable
    {
        private TcpClient? _client;
        private NetworkStream? _stream;
        private CancellationTokenSource? _cts;
        private Task? _receiveTask;
        private readonly JsonSerializerOptions _jsonOptions;

        /// <summary>
        /// 是否已连接
        /// </summary>
        public bool IsConnected => _client?.Connected ?? false;

        /// <summary>
        /// 收到数据事件
        /// </summary>
        public event EventHandler<DataPacket>? DataReceived;

        /// <summary>
        /// 连接断开事件
        /// </summary>
        public event EventHandler? Disconnected;

        /// <summary>
        /// 错误事件
        /// </summary>
        public event EventHandler<string>? ErrorOccurred;

        /// <summary>
        /// 状态变更事件
        /// </summary>
        public event EventHandler<string>? StatusChanged;

        public PlcDataClient()
        {
            _jsonOptions = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                PropertyNameCaseInsensitive = true
            };
        }

        /// <summary>
        /// 连接到数据转发服务
        /// </summary>
        /// <param name="host">服务器地址</param>
        /// <param name="port">服务器端口</param>
        public async Task<bool> ConnectAsync(string host, int port)
        {
            try
            {
                Disconnect();

                _client = new TcpClient();
                StatusChanged?.Invoke(this, $"正在连接到 {host}:{port}...");

                await _client.ConnectAsync(host, port);
                _stream = _client.GetStream();

                _cts = new CancellationTokenSource();
                _receiveTask = Task.Run(() => ReceiveDataAsync(_cts.Token));

                StatusChanged?.Invoke(this, $"已连接到 {host}:{port}");
                return true;
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(this, $"连接失败: {ex.Message}");
                StatusChanged?.Invoke(this, "连接失败");
                return false;
            }
        }

        /// <summary>
        /// 断开连接
        /// </summary>
        public void Disconnect()
        {
            try
            {
                _cts?.Cancel();
                _stream?.Close();
                _client?.Close();
            }
            catch { }
            finally
            {
                _client = null;
                _stream = null;
                _cts?.Dispose();
                _cts = null;
            }
        }

        /// <summary>
        /// 接收数据循环
        /// </summary>
        private async Task ReceiveDataAsync(CancellationToken cancellationToken)
        {
            var buffer = new byte[65536];
            var dataBuffer = new StringBuilder();

            try
            {
                while (!cancellationToken.IsCancellationRequested && _stream != null)
                {
                    int bytesRead = await _stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken);
                    if (bytesRead == 0)
                    {
                        // 连接断开
                        break;
                    }

                    string data = Encoding.UTF8.GetString(buffer, 0, bytesRead);
                    dataBuffer.Append(data);

                    // 处理接收到的数据（按换行符分割）
                    string bufferContent = dataBuffer.ToString();
                    int newlineIndex;
                    while ((newlineIndex = bufferContent.IndexOf('\n')) >= 0)
                    {
                        string jsonLine = bufferContent.Substring(0, newlineIndex).Trim();
                        bufferContent = bufferContent.Substring(newlineIndex + 1);

                        if (!string.IsNullOrEmpty(jsonLine))
                        {
                            try
                            {
                                var packet = JsonSerializer.Deserialize<DataPacket>(jsonLine, _jsonOptions);
                                if (packet != null)
                                {
                                    DataReceived?.Invoke(this, packet);
                                }
                            }
                            catch (JsonException ex)
                            {
                                ErrorOccurred?.Invoke(this, $"JSON解析错误: {ex.Message}");
                            }
                        }
                    }
                    dataBuffer.Clear();
                    dataBuffer.Append(bufferContent);
                }
            }
            catch (OperationCanceledException)
            {
                // 正常取消
            }
            catch (Exception ex)
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    ErrorOccurred?.Invoke(this, $"接收数据错误: {ex.Message}");
                }
            }
            finally
            {
                StatusChanged?.Invoke(this, "连接已断开");
                Disconnected?.Invoke(this, EventArgs.Empty);
            }
        }

        public void Dispose()
        {
            Disconnect();
        }
    }
}
