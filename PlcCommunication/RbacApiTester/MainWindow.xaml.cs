using System.Diagnostics;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;

namespace RbacApiTester;

public partial class MainWindow : Window
{
    private readonly HttpClient _httpClient;
    private readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };
    private readonly JsonSerializerOptions _jsonCamel = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    // TCP
    private TcpClient? _tcpClient;
    private NetworkStream? _tcpStream;
    private CancellationTokenSource? _tcpCts;

    // WebSocket
    private ClientWebSocket? _wsClient;
    private CancellationTokenSource? _wsCts;

    // MQTT
    private IMqttClient? _mqttClient;

    public MainWindow()
    {
        InitializeComponent();
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    }

    #region Helpers

    private void AppendLog(TextBox logBox, string message)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (logBox.Text.Length > 200000) logBox.Text = logBox.Text[100000..];
            logBox.AppendText($"[{DateTime.Now:HH:mm:ss.fff}] {message}\r\n");
            logBox.ScrollToEnd();
        });
    }

    private string FormatJson(string raw)
    {
        try
        {
            var doc = JsonDocument.Parse(raw);
            return JsonSerializer.Serialize(doc, _jsonOptions);
        }
        catch { return raw; }
    }

    #endregion

    #region RBAC API Tab

    private async void BtnTestConnection_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            TxtStatusBar.Text = "正在测试连接...";
            var uri = new Uri(TxtBaseUrl.Text.TrimEnd('/'));
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(uri.Host, uri.Port);
            tcp.Close();
            TxtStatusBar.Text = $"连接成功: {uri.Host}:{uri.Port}";
            MessageBox.Show($"TCP 连接 {uri.Host}:{uri.Port} 成功!", "连接测试", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            TxtStatusBar.Text = "连接失败";
            MessageBox.Show($"连接失败: {ex.Message}", "连接测试", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Api_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        var parts = tag.Split('|');
        if (parts.Length < 3) return;
        string method = parts[0], path = parts[1], desc = parts[2];
        string body = parts.Length > 3 ? parts[3] : "";
        for (int i = 0; i < CmbMethod.Items.Count; i++)
            if (((ComboBoxItem)CmbMethod.Items[i]).Content.ToString() == method) { CmbMethod.SelectedIndex = i; break; }
        TxtPath.Text = path;
        TxtRequestBody.Text = body;
        TxtApiName.Text = $"{method} {path}";
        TxtApiDesc.Text = desc;
        TxtStatus.Text = ""; TxtElapsed.Text = ""; TxtResponse.Text = "";
    }

    private async void BtnSend_Click(object sender, RoutedEventArgs e)
    {
        string baseUrl = TxtBaseUrl.Text.TrimEnd('/');
        string apiKey = TxtApiKey.Text.Trim();
        string method = ((ComboBoxItem)CmbMethod.SelectedItem).Content.ToString()!;
        string path = TxtPath.Text.Trim();
        string body = TxtRequestBody.Text.Trim();
        if (string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(path)) { MessageBox.Show("请输入 Base URL 和路径"); return; }

        BtnSend.IsEnabled = false;
        TxtStatusBar.Text = $"正在发送 {method} {path} ...";
        TxtStatus.Text = ""; TxtElapsed.Text = ""; TxtResponse.Text = "";
        try
        {
            var request = new HttpRequestMessage(new HttpMethod(method), baseUrl + path);
            if (!string.IsNullOrEmpty(apiKey)) request.Headers.Add("X-Api-Key", apiKey);
            if (!string.IsNullOrEmpty(body) && method != "GET" && method != "DELETE")
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            var sw = Stopwatch.StartNew();
            var response = await _httpClient.SendAsync(request);
            sw.Stop();
            int statusCode = (int)response.StatusCode;
            string responseBody = await response.Content.ReadAsStringAsync();
            responseBody = FormatJson(responseBody);
            TxtStatus.Text = $"{statusCode} {response.StatusCode}";
            TxtStatus.Foreground = statusCode is >= 200 and < 300 ? System.Windows.Media.Brushes.Green : System.Windows.Media.Brushes.Red;
            TxtElapsed.Text = $"{sw.ElapsedMilliseconds}ms";
            TxtResponse.Text = responseBody;
            TxtStatusBar.Text = $"{method} {path} -> {statusCode} ({sw.ElapsedMilliseconds}ms)";
        }
        catch (TaskCanceledException) { TxtStatus.Text = "TIMEOUT"; TxtResponse.Text = "请求超时 (15秒)"; }
        catch (Exception ex) { TxtStatus.Text = "ERROR"; TxtResponse.Text = $"请求失败:\n{ex.Message}"; TxtStatusBar.Text = $"请求失败: {ex.Message}"; }
        finally { BtnSend.IsEnabled = true; }
    }

    #endregion

    #region TCP 转发测试

    private async void BtnTcpConnect_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string host = TxtTcpHost.Text.Trim();
            int port = int.Parse(TxtTcpPort.Text.Trim());

            _tcpClient = new TcpClient();
            await _tcpClient.ConnectAsync(host, port);
            _tcpStream = _tcpClient.GetStream();
            _tcpCts = new CancellationTokenSource();

            BtnTcpConnect.IsEnabled = false;
            BtnTcpDisconnect.IsEnabled = true;
            TxtTcpStatus.Text = "已连接";
            TxtTcpStatus.Foreground = System.Windows.Media.Brushes.Green;
            AppendLog(TxtTcpLog, $"已连接到 {host}:{port}");

            _ = Task.Run(async () => await TcpReceiveLoop(_tcpCts.Token));
        }
        catch (Exception ex)
        {
            AppendLog(TxtTcpLog, $"连接失败: {ex.Message}");
            MessageBox.Show($"TCP 连接失败: {ex.Message}");
        }
    }

    private async Task TcpReceiveLoop(CancellationToken ct)
    {
        var buffer = new byte[65536];
        var sb = new StringBuilder();

        try
        {
            while (!ct.IsCancellationRequested && _tcpStream != null)
            {
                int n = await _tcpStream.ReadAsync(buffer, 0, buffer.Length, ct);
                if (n == 0) break;

                sb.Append(Encoding.UTF8.GetString(buffer, 0, n));
                string content = sb.ToString();
                int idx;
                while ((idx = content.IndexOf('\n')) >= 0)
                {
                    string line = content[..idx].Trim();
                    content = content[(idx + 1)..];

                    if (string.IsNullOrEmpty(line)) continue;

                    // 解析类型
                    string type = "unknown";
                    try
                    {
                        using var doc = JsonDocument.Parse(line);
                        type = doc.RootElement.TryGetProperty("type", out var t) ? t.GetString() ?? "unknown" : "unknown";
                    }
                    catch { }

                    if (type == "authRequired")
                    {
                        AppendLog(TxtTcpLog, "[认证] 服务端要求认证");

                        // 自动发送认证
                        bool doAuth = false;
                        string username = "", apiKey = "";
                        Dispatcher.Invoke(() => { doAuth = ChkTcpAuth.IsChecked == true; username = TxtTcpUsername.Text; apiKey = TxtTcpApiKey.Text; });
                        if (doAuth)
                        {
                            var authJson = JsonSerializer.Serialize(new { type = "auth", username, apiKey }, _jsonCamel) + "\n";
                            await _tcpStream.WriteAsync(Encoding.UTF8.GetBytes(authJson), ct);
                            AppendLog(TxtTcpLog, $"[认证] 已发送认证: {username}");
                        }
                    }
                    else if (type == "authResult")
                    {
                        AppendLog(TxtTcpLog, $"[认证结果] {FormatJson(line)}");
                    }
                    else if (type == "variables")
                    {
                        // 统计变量数
                        int count = 0;
                        try { using var doc = JsonDocument.Parse(line); count = doc.RootElement.GetProperty("variables").GetArrayLength(); } catch { }
                        AppendLog(TxtTcpLog, $"[变量数据] 收到 {count} 个变量");
                        AppendLog(TxtTcpLog, FormatJson(line));
                    }
                    else if (type == "writeResult")
                    {
                        AppendLog(TxtTcpLog, $"[写入结果] {FormatJson(line)}");
                    }
                    else
                    {
                        AppendLog(TxtTcpLog, $"[{type}] {FormatJson(line)}");
                    }
                }
                sb.Clear();
                sb.Append(content);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { AppendLog(TxtTcpLog, $"接收错误: {ex.Message}"); }
        finally
        {
            Dispatcher.BeginInvoke(() =>
            {
                TxtTcpStatus.Text = "已断开";
                TxtTcpStatus.Foreground = System.Windows.Media.Brushes.Red;
                BtnTcpConnect.IsEnabled = true;
                BtnTcpDisconnect.IsEnabled = false;
            });
            AppendLog(TxtTcpLog, "连接已断开");
        }
    }

    private void BtnTcpDisconnect_Click(object sender, RoutedEventArgs e)
    {
        _tcpCts?.Cancel();
        _tcpStream?.Close();
        _tcpClient?.Close();
        _tcpClient = null;
        _tcpStream = null;
    }

    private async void BtnTcpWrite_Click(object sender, RoutedEventArgs e)
    {
        if (_tcpStream == null || _tcpClient?.Connected != true)
        {
            MessageBox.Show("请先连接 TCP 服务");
            return;
        }

        try
        {
            var writeReq = new
            {
                type = "write",
                requestId = Guid.NewGuid().ToString(),
                stationName = TxtTcpStation.Text.Trim(),
                variableName = TxtTcpVarName.Text.Trim(),
                address = TxtTcpVarAddr.Text.Trim(),
                dataType = ((ComboBoxItem)CmbTcpDataType.SelectedItem).Content.ToString(),
                value = ParseValue(TxtTcpWriteValue.Text.Trim())
            };
            var json = JsonSerializer.Serialize(writeReq, _jsonCamel) + "\n";
            await _tcpStream.WriteAsync(Encoding.UTF8.GetBytes(json));
            AppendLog(TxtTcpLog, $"[写入请求] {FormatJson(json.TrimEnd())}");
        }
        catch (Exception ex)
        {
            AppendLog(TxtTcpLog, $"写入失败: {ex.Message}");
        }
    }

    #endregion

    #region WebSocket 转发测试

    private async void BtnWsConnect_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _wsClient = new ClientWebSocket();
            _wsCts = new CancellationTokenSource();
            await _wsClient.ConnectAsync(new Uri(TxtWsUrl.Text.Trim()), _wsCts.Token);

            BtnWsConnect.IsEnabled = false;
            BtnWsDisconnect.IsEnabled = true;
            TxtWsStatus.Text = "已连接";
            TxtWsStatus.Foreground = System.Windows.Media.Brushes.Green;
            AppendLog(TxtWsLog, $"已连接到 {TxtWsUrl.Text}");

            _ = Task.Run(async () => await WsReceiveLoop(_wsCts.Token));
        }
        catch (Exception ex)
        {
            AppendLog(TxtWsLog, $"连接失败: {ex.Message}");
            MessageBox.Show($"WebSocket 连接失败: {ex.Message}");
        }
    }

    private async Task WsReceiveLoop(CancellationToken ct)
    {
        var buffer = new byte[65536];
        var sb = new StringBuilder();

        try
        {
            while (!ct.IsCancellationRequested && _wsClient?.State == WebSocketState.Open)
            {
                var result = await _wsClient.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                if (result.MessageType == WebSocketMessageType.Close) break;

                sb.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));

                if (result.EndOfMessage)
                {
                    string msg = sb.ToString().Trim();
                    sb.Clear();
                    if (string.IsNullOrEmpty(msg)) continue;

                    string type = "unknown";
                    try { using var doc = JsonDocument.Parse(msg); type = doc.RootElement.TryGetProperty("type", out var t) ? t.GetString() ?? "unknown" : "unknown"; } catch { }

                    if (type == "authRequired")
                    {
                        AppendLog(TxtWsLog, "[认证] 服务端要求认证");
                        bool doAuth = false;
                        string username = "", apiKey = "";
                        Dispatcher.Invoke(() => { doAuth = ChkWsAuth.IsChecked == true; username = TxtWsUsername.Text; apiKey = TxtWsApiKey.Text; });
                        if (doAuth)
                        {
                            var authJson = JsonSerializer.Serialize(new { type = "auth", username, apiKey }, _jsonCamel);
                            await _wsClient.SendAsync(Encoding.UTF8.GetBytes(authJson), WebSocketMessageType.Text, true, ct);
                            AppendLog(TxtWsLog, $"[认证] 已发送认证: {username}");
                        }
                    }
                    else if (type == "variables")
                    {
                        int count = 0;
                        try { using var doc = JsonDocument.Parse(msg); count = doc.RootElement.GetProperty("variables").GetArrayLength(); } catch { }
                        AppendLog(TxtWsLog, $"[变量数据] 收到 {count} 个变量");
                        AppendLog(TxtWsLog, FormatJson(msg));
                    }
                    else if (type == "writeResult")
                    {
                        AppendLog(TxtWsLog, $"[写入结果] {FormatJson(msg)}");
                    }
                    else
                    {
                        AppendLog(TxtWsLog, $"[{type}] {FormatJson(msg)}");
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { AppendLog(TxtWsLog, $"接收错误: {ex.Message}"); }
        finally
        {
            Dispatcher.BeginInvoke(() =>
            {
                TxtWsStatus.Text = "已断开";
                TxtWsStatus.Foreground = System.Windows.Media.Brushes.Red;
                BtnWsConnect.IsEnabled = true;
                BtnWsDisconnect.IsEnabled = false;
            });
            AppendLog(TxtWsLog, "连接已断开");
        }
    }

    private void BtnWsDisconnect_Click(object sender, RoutedEventArgs e)
    {
        _wsCts?.Cancel();
        try { _wsClient?.Dispose(); } catch { }
        _wsClient = null;
    }

    private async void BtnWsWrite_Click(object sender, RoutedEventArgs e)
    {
        if (_wsClient?.State != WebSocketState.Open)
        {
            MessageBox.Show("请先连接 WebSocket 服务");
            return;
        }

        try
        {
            var writeReq = new
            {
                type = "write",
                requestId = Guid.NewGuid().ToString(),
                stationName = TxtWsStation.Text.Trim(),
                variableName = TxtWsVarName.Text.Trim(),
                address = TxtWsVarAddr.Text.Trim(),
                dataType = ((ComboBoxItem)CmbWsDataType.SelectedItem).Content.ToString(),
                value = ParseValue(TxtWsWriteValue.Text.Trim())
            };
            var json = JsonSerializer.Serialize(writeReq, _jsonCamel);
            await _wsClient.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);
            AppendLog(TxtWsLog, $"[写入请求] {FormatJson(json)}");
        }
        catch (Exception ex)
        {
            AppendLog(TxtWsLog, $"写入失败: {ex.Message}");
        }
    }

    #endregion

    #region MQTT 转发测试

    private async void BtnMqttConnect_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var factory = new MqttFactory();
            _mqttClient = factory.CreateMqttClient();

            var builder = new MqttClientOptionsBuilder()
                .WithTcpServer(TxtMqttHost.Text.Trim(), int.Parse(TxtMqttPort.Text.Trim()))
                .WithClientId(TxtMqttClientId.Text.Trim())
                .WithCleanSession();

            if (ChkMqttAuth.IsChecked == true)
                builder.WithCredentials(TxtMqttUsername.Text.Trim(), TxtMqttPassword.Text.Trim());

            _mqttClient.ApplicationMessageReceivedAsync += ea =>
            {
                string topic = ea.ApplicationMessage.Topic;
                string payload = Encoding.UTF8.GetString(ea.ApplicationMessage.PayloadSegment);
                AppendLog(TxtMqttLog, $"[{topic}] {FormatJson(payload)}");
                return Task.CompletedTask;
            };

            _mqttClient.DisconnectedAsync += ea =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    TxtMqttStatus.Text = "已断开";
                    TxtMqttStatus.Foreground = System.Windows.Media.Brushes.Red;
                    BtnMqttConnect.IsEnabled = true;
                    BtnMqttDisconnect.IsEnabled = false;
                });
                AppendLog(TxtMqttLog, $"已断开: {ea.Reason}");
                return Task.CompletedTask;
            };

            await _mqttClient.ConnectAsync(builder.Build());

            BtnMqttConnect.IsEnabled = false;
            BtnMqttDisconnect.IsEnabled = true;
            TxtMqttStatus.Text = "已连接";
            TxtMqttStatus.Foreground = System.Windows.Media.Brushes.Green;
            AppendLog(TxtMqttLog, $"已连接到 MQTT Broker {TxtMqttHost.Text}:{TxtMqttPort.Text}");
        }
        catch (Exception ex)
        {
            AppendLog(TxtMqttLog, $"连接失败: {ex.Message}");
            MessageBox.Show($"MQTT 连接失败: {ex.Message}");
        }
    }

    private async void BtnMqttDisconnect_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_mqttClient?.IsConnected == true)
                await _mqttClient.DisconnectAsync();
        }
        catch { }
    }

    private async void BtnMqttSubscribe_Click(object sender, RoutedEventArgs e)
    {
        if (_mqttClient?.IsConnected != true)
        {
            MessageBox.Show("请先连接 MQTT Broker");
            return;
        }

        try
        {
            string topic = TxtMqttSubTopic.Text.Trim();
            var subOptions = new MqttClientSubscribeOptionsBuilder()
                .WithTopicFilter(topic, MqttQualityOfServiceLevel.AtMostOnce)
                .Build();
            await _mqttClient.SubscribeAsync(subOptions);
            AppendLog(TxtMqttLog, $"[订阅成功] {topic}");
        }
        catch (Exception ex)
        {
            AppendLog(TxtMqttLog, $"订阅失败: {ex.Message}");
        }
    }

    private async void BtnMqttPublish_Click(object sender, RoutedEventArgs e)
    {
        if (_mqttClient?.IsConnected != true)
        {
            MessageBox.Show("请先连接 MQTT Broker");
            return;
        }

        try
        {
            string topic = TxtMqttPubTopic.Text.Trim();
            var writeReq = new
            {
                requestId = Guid.NewGuid().ToString(),
                variableName = TxtMqttVarName.Text.Trim(),
                address = TxtMqttVarAddr.Text.Trim(),
                dataType = "Real",
                value = ParseValue(TxtMqttWriteValue.Text.Trim())
            };
            var json = JsonSerializer.Serialize(writeReq, _jsonCamel);

            var msg = new MqttApplicationMessageBuilder()
                .WithTopic(topic)
                .WithPayload(json)
                .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtMostOnce)
                .Build();
            await _mqttClient.PublishAsync(msg);
            AppendLog(TxtMqttLog, $"[发布到 {topic}] {FormatJson(json)}");
        }
        catch (Exception ex)
        {
            AppendLog(TxtMqttLog, $"发布失败: {ex.Message}");
        }
    }

    #endregion

    #region Utils

    private static object ParseValue(string text)
    {
        if (bool.TryParse(text, out bool b)) return b;
        if (int.TryParse(text, out int i)) return i;
        if (double.TryParse(text, out double d)) return d;
        return text;
    }

    #endregion

    protected override void OnClosed(EventArgs e)
    {
        _httpClient.Dispose();
        _tcpCts?.Cancel(); _tcpStream?.Close(); _tcpClient?.Close();
        _wsCts?.Cancel(); try { _wsClient?.Dispose(); } catch { }
        try { _mqttClient?.DisconnectAsync().Wait(2000); } catch { }
        base.OnClosed(e);
    }
}
