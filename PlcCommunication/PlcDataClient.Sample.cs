using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace PlcDataClient
{
    /// <summary>
    /// 变量数据模型
    /// </summary>
    public class VariableData
    {
        public string Name { get; set; } = string.Empty;
        public string Address { get; set; } = string.Empty;
        public string DataType { get; set; } = string.Empty;
        public object? Value { get; set; }
        public string StationName { get; set; } = string.Empty;
        public string Remark { get; set; } = string.Empty;
    }

    /// <summary>
    /// 数据包模型
    /// </summary>
    public class DataPacket
    {
        public string Type { get; set; } = string.Empty;
        public DateTime Timestamp { get; set; }
        public List<VariableData> Variables { get; set; } = new();
        public string? Message { get; set; }
    }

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
                _client = new TcpClient();
                await _client.ConnectAsync(host, port);
                _stream = _client.GetStream();

                _cts = new CancellationTokenSource();
                _receiveTask = Task.Run(() => ReceiveDataAsync(_cts.Token));

                return true;
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(this, $"连接失败: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 断开连接
        /// </summary>
        public void Disconnect()
        {
            _cts?.Cancel();
            _stream?.Close();
            _client?.Close();
            _client = null;
            _stream = null;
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
                Disconnected?.Invoke(this, EventArgs.Empty);
            }
        }

        public void Dispose()
        {
            Disconnect();
            _cts?.Dispose();
        }
    }

    /// <summary>
    /// 使用示例
    /// </summary>
    class Program
    {
        static async Task Main(string[] args)
        {
            Console.WriteLine("PLC数据接收客户端示例");
            Console.WriteLine("=======================\n");

            var client = new PlcDataClient();

            // 订阅事件
            client.DataReceived += (sender, packet) =>
            {
                Console.WriteLine($"\n[{packet.Timestamp:HH:mm:ss}] 收到数据 ({packet.Variables.Count} 个变量):");
                foreach (var variable in packet.Variables)
                {
                    Console.WriteLine($"  {variable.StationName}/{variable.Name} ({variable.DataType}): {variable.Value}");
                }
            };

            client.Disconnected += (sender, e) =>
            {
                Console.WriteLine("\n连接已断开");
            };

            client.ErrorOccurred += (sender, msg) =>
            {
                Console.WriteLine($"\n错误: {msg}");
            };

            // 连接到服务器
            string host = "127.0.0.1"; // 服务器地址
            int port = 8888;           // 服务器端口

            Console.Write($"请输入服务器地址 (默认: {host}): ");
            string? inputHost = Console.ReadLine();
            if (!string.IsNullOrWhiteSpace(inputHost))
            {
                host = inputHost;
            }

            Console.Write($"请输入服务器端口 (默认: {port}): ");
            string? inputPort = Console.ReadLine();
            if (int.TryParse(inputPort, out int parsedPort))
            {
                port = parsedPort;
            }

            Console.WriteLine($"\n正在连接到 {host}:{port}...");

            if (await client.ConnectAsync(host, port))
            {
                Console.WriteLine("连接成功！正在接收数据...");
                Console.WriteLine("按 Enter 键退出\n");

                Console.ReadLine();
            }
            else
            {
                Console.WriteLine("连接失败！");
            }

            client.Dispose();
        }
    }
}
