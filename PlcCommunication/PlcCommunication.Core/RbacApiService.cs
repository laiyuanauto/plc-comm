using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PlcCommunication.Core;

public class RbacApiService : IDisposable
{
    private TcpListener? _tcpListener;

    private CancellationTokenSource? _cts;

    private Task? _acceptTask;

    private volatile bool _isRunning;

    private int _port;

    private readonly IRbacRequestHandler _handler;

    private const int MaxRestartAttempts = 5;

    private const int RestartDelayMs = 3000;

    private readonly JsonSerializerOptions _jsonOptions = new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public bool IsRunning => _isRunning;

    public int Port => _port;

    public event EventHandler<string>? StatusChanged;

    public event EventHandler<string>? ErrorOccurred;

    /// <summary>
    /// 服务意外停止时触发（非主动调用 Stop 导致的停止）
    /// </summary>
    public event EventHandler? Stopped;

    public RbacApiService(IRbacRequestHandler handler)
    {
        _handler = handler;
    }

    public void Start(int port = 8890)
    {
        if (_isRunning)
        {
            return;
        }
        try
        {
            _port = port;
            _cts = new CancellationTokenSource();
            _tcpListener = new TcpListener(IPAddress.Any, port);
            _tcpListener.Start();
            _isRunning = true;
            _acceptTask = Task.Run(() => AcceptRequestsWithRestartAsync(_cts.Token));
            RaiseStatusChanged($"RBAC API 服务已启动，端口: {port}，地址: http://localhost:{port}/api/");
        }
        catch (Exception ex)
        {
            _isRunning = false;
            RaiseError("启动 RBAC API 服务失败: " + ex.Message);
            throw;
        }
    }

    public void Stop()
    {
        if (!_isRunning)
        {
            return;
        }
        try
        {
            _cts?.Cancel();
            _tcpListener?.Stop();
            _tcpListener = null;
            _isRunning = false;
            RaiseStatusChanged("RBAC API 服务已停止");
        }
        catch (Exception ex)
        {
            RaiseError("停止 RBAC API 服务失败: " + ex.Message);
        }
    }

    /// <summary>
    /// 带自动重启的 accept 循环包装器
    /// </summary>
    private async Task AcceptRequestsWithRestartAsync(CancellationToken ct)
    {
        int restartCount = 0;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await AcceptRequestsAsync(ct);

                // 如果是主动取消，直接退出
                if (ct.IsCancellationRequested)
                    break;

                // accept 循环意外退出，尝试重启
                restartCount++;
                if (restartCount > MaxRestartAttempts)
                {
                    RaiseError($"RBAC API 服务连续 {MaxRestartAttempts} 次异常退出，已停止自动重启");
                    break;
                }

                RaiseError($"RBAC API accept 循环意外退出，{RestartDelayMs / 1000} 秒后尝试第 {restartCount} 次重启...");
                await Task.Delay(RestartDelayMs, ct);

                // 重建 TcpListener
                try
                {
                    _tcpListener?.Stop();
                }
                catch { }

                _tcpListener = new TcpListener(IPAddress.Any, _port);
                _tcpListener.Start();
                RaiseStatusChanged($"RBAC API 服务已重启（第 {restartCount} 次），端口: {_port}");
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) break;

                restartCount++;
                if (restartCount > MaxRestartAttempts)
                {
                    RaiseError($"RBAC API 服务重启失败 ({ex.Message})，已达最大重试次数，停止服务");
                    break;
                }

                RaiseError($"RBAC API 服务重启失败: {ex.Message}，{RestartDelayMs / 1000} 秒后重试...");
                try { await Task.Delay(RestartDelayMs, ct); } catch { break; }
            }
        }

        // accept 循环彻底退出，更新状态
        if (!ct.IsCancellationRequested)
        {
            // 非主动停止 —— 通知外部
            _isRunning = false;
            try { _tcpListener?.Stop(); } catch { }
            _tcpListener = null;
            RaiseStatusChanged("RBAC API 服务已意外停止");
            try { Stopped?.Invoke(this, EventArgs.Empty); } catch { }
        }
    }

    private async Task AcceptRequestsAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _tcpListener != null)
        {
            try
            {
                TcpClient tcpClient = await _tcpListener.AcceptTcpClientAsync(ct);
                _ = HandleTcpClientAsync(tcpClient, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                // TcpListener 被外部释放，退出循环让上层决定是否重启
                if (!ct.IsCancellationRequested)
                    return;
                break;
            }
            catch (SocketException ex)
            {
                // 非取消导致的 Socket 异常，记录后继续接受
                RaiseError($"接受请求 Socket 异常: {ex.SocketErrorCode} - {ex.Message}");
                // 短暂等待避免紧密循环
                try { await Task.Delay(100, ct); } catch { break; }
            }
            catch (Exception ex)
            {
                RaiseError("接受请求异常: " + ex.Message);
                // 短暂等待避免紧密循环
                try { await Task.Delay(100, ct); } catch { break; }
            }
        }
    }

    private async Task HandleTcpClientAsync(TcpClient tcpClient, CancellationToken ct)
    {
        try
        {
            using (tcpClient)
            {
                tcpClient.ReceiveTimeout = 30000;
                tcpClient.SendTimeout = 30000;
                using var stream = tcpClient.GetStream();

                // Read the HTTP request
                var requestData = await ReadHttpRequestAsync(stream, ct);
                if (requestData == null)
                {
                    return;
                }

                // Parse the HTTP request
                var (httpMethod, path, headers, body) = ParseHttpRequest(requestData);
                if (httpMethod == null || path == null)
                {
                    await WriteHttpResponseAsync(stream, 400, "Bad Request", null);
                    return;
                }

                // Get client IP
                string? clientIp = (tcpClient.Client.RemoteEndPoint as IPEndPoint)?.Address?.ToString();
                bool isLocal = IsLocalRequest(tcpClient.Client.RemoteEndPoint as IPEndPoint);

                // Handle CORS preflight
                var corsHeaders = GetCorsHeaders();

                if (httpMethod == "OPTIONS")
                {
                    await WriteHttpResponseAsync(stream, 200, "OK", null, corsHeaders);
                    return;
                }

                // Check if path starts with /api/
                if (!path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) &&
                    !path.Equals("/api", StringComparison.OrdinalIgnoreCase))
                {
                    var notFoundBody = JsonSerializer.Serialize(new
                    {
                        success = false,
                        message = "Not Found. 请使用 /api/ 路径访问接口。"
                    }, _jsonOptions);
                    await WriteHttpResponseAsync(stream, 404, "Not Found", notFoundBody, corsHeaders);
                    return;
                }

                // API Key validation
                headers.TryGetValue("x-api-key", out string? apiKey);
                bool isMqttPath = path.StartsWith("/api/mqtt/", StringComparison.OrdinalIgnoreCase);

                if (!isLocal && !isMqttPath && !_handler.ValidateApiKey(apiKey))
                {
                    var unauthorizedBody = JsonSerializer.Serialize(new
                    {
                        success = false,
                        message = "无效的 API Key"
                    }, _jsonOptions);
                    await WriteHttpResponseAsync(stream, 401, "Unauthorized", unauthorizedBody, corsHeaders);
                    return;
                }

                // Handle the request
                RbacApiResponse rbacApiResponse = await _handler.HandleRequestAsync(httpMethod, path, body, apiKey, clientIp);
                string? responseBody = rbacApiResponse.Body != null
                    ? JsonSerializer.Serialize(rbacApiResponse.Body, _jsonOptions)
                    : null;
                await WriteHttpResponseAsync(stream, rbacApiResponse.StatusCode, GetReasonPhrase(rbacApiResponse.StatusCode), responseBody, corsHeaders);
            }
        }
        catch (Exception ex)
        {
            RaiseError("处理请求异常: " + ex.Message);
        }
    }

    /// <summary>
    /// 安全触发 StatusChanged 事件，防止事件处理程序异常影响调用方
    /// </summary>
    private void RaiseStatusChanged(string message)
    {
        try { StatusChanged?.Invoke(this, message); }
        catch { }
    }

    /// <summary>
    /// 安全触发 ErrorOccurred 事件，防止事件处理程序异常影响调用方
    /// </summary>
    private void RaiseError(string message)
    {
        try { ErrorOccurred?.Invoke(this, message); }
        catch { }
    }

    private static readonly byte[] HeaderEndMarker = { 0x0D, 0x0A, 0x0D, 0x0A }; // \r\n\r\n

    private static async Task<string?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int headerEndPos = -1;
        int contentLength = 0;

        while (true)
        {
            int bytesRead;
            try
            {
                bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length, ct);
            }
            catch
            {
                return null;
            }

            if (bytesRead == 0)
            {
                return null;
            }

            ms.Write(buffer, 0, bytesRead);

            // Find \r\n\r\n in the raw bytes if not found yet
            if (headerEndPos < 0)
            {
                byte[] allBytes = ms.ToArray();
                headerEndPos = FindBytes(allBytes, HeaderEndMarker);
                if (headerEndPos >= 0)
                {
                    // Parse headers as ASCII to get Content-Length
                    string headerSection = Encoding.ASCII.GetString(allBytes, 0, headerEndPos);
                    foreach (var line in headerSection.Split("\r\n"))
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        {
                            var val = line.Substring("Content-Length:".Length).Trim();
                            int.TryParse(val, out contentLength);
                        }
                    }
                }
            }

            // Check if the full request has been received
            if (headerEndPos >= 0)
            {
                int bodyStartPos = headerEndPos + 4;
                long bodyReceived = ms.Length - bodyStartPos;
                if (bodyReceived >= contentLength)
                {
                    return Encoding.UTF8.GetString(ms.ToArray());
                }
            }

            // Safety limit: 1MB
            if (ms.Length > 1024 * 1024)
            {
                return null;
            }
        }
    }

    private static int FindBytes(byte[] haystack, byte[] needle)
    {
        for (int i = 0; i <= haystack.Length - needle.Length; i++)
        {
            bool found = true;
            for (int j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j])
                {
                    found = false;
                    break;
                }
            }
            if (found) return i;
        }
        return -1;
    }

    private static (string? method, string? path, ConcurrentDictionary<string, string> headers, string? body) ParseHttpRequest(string requestData)
    {
        var headers = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        int headerEndIndex = requestData.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (headerEndIndex < 0)
        {
            return (null, null, headers, null);
        }

        string headerSection = requestData.Substring(0, headerEndIndex);
        string? body = headerEndIndex + 4 < requestData.Length
            ? requestData.Substring(headerEndIndex + 4)
            : null;

        var lines = headerSection.Split("\r\n");
        if (lines.Length == 0)
        {
            return (null, null, headers, null);
        }

        // Parse request line: "GET /api/users HTTP/1.1"
        var requestLineParts = lines[0].Split(' ');
        if (requestLineParts.Length < 2)
        {
            return (null, null, headers, null);
        }

        string method = requestLineParts[0];
        string fullPath = requestLineParts[1];

        // Parse headers
        for (int i = 1; i < lines.Length; i++)
        {
            int colonIndex = lines[i].IndexOf(':');
            if (colonIndex > 0)
            {
                string key = lines[i].Substring(0, colonIndex).Trim();
                string value = lines[i].Substring(colonIndex + 1).Trim();
                headers[key] = value;
            }
        }

        // The path includes query string
        string path = fullPath;

        return (method, path, headers, body);
    }

    private static bool IsLocalRequest(IPEndPoint? remoteEndPoint)
    {
        if (remoteEndPoint == null)
        {
            return false;
        }
        return IPAddress.IsLoopback(remoteEndPoint.Address);
    }

    private static Dictionary<string, string> GetCorsHeaders()
    {
        return new Dictionary<string, string>
        {
            { "Access-Control-Allow-Origin", "*" },
            { "Access-Control-Allow-Methods", "GET, POST, PUT, DELETE, OPTIONS" },
            { "Access-Control-Allow-Headers", "Content-Type, X-Api-Key" }
        };
    }

    private static async Task WriteHttpResponseAsync(NetworkStream stream, int statusCode, string reasonPhrase, string? body, Dictionary<string, string>? extraHeaders = null)
    {
        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {statusCode} {reasonPhrase}\r\n");
        sb.Append("Connection: close\r\n");

        if (extraHeaders != null)
        {
            foreach (var kv in extraHeaders)
            {
                sb.Append($"{kv.Key}: {kv.Value}\r\n");
            }
        }

        if (body != null)
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
            sb.Append("Content-Type: application/json; charset=utf-8\r\n");
            sb.Append($"Content-Length: {bodyBytes.Length}\r\n");
            sb.Append("\r\n");

            byte[] headerBytes = Encoding.UTF8.GetBytes(sb.ToString());
            await stream.WriteAsync(headerBytes, 0, headerBytes.Length);
            await stream.WriteAsync(bodyBytes, 0, bodyBytes.Length);
        }
        else
        {
            sb.Append("Content-Length: 0\r\n");
            sb.Append("\r\n");

            byte[] headerBytes = Encoding.UTF8.GetBytes(sb.ToString());
            await stream.WriteAsync(headerBytes, 0, headerBytes.Length);
        }

        await stream.FlushAsync();
    }

    private static string GetReasonPhrase(int statusCode)
    {
        return statusCode switch
        {
            200 => "OK",
            201 => "Created",
            204 => "No Content",
            400 => "Bad Request",
            401 => "Unauthorized",
            403 => "Forbidden",
            404 => "Not Found",
            405 => "Method Not Allowed",
            500 => "Internal Server Error",
            _ => "Unknown"
        };
    }

    public void Dispose()
    {
        Stop();
        GC.SuppressFinalize(this);
    }
}
