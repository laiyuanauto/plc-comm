using System.Net.Http;

Console.WriteLine("=== RBAC API 测试工具 ===");
Console.WriteLine();

string baseUrl = "http://192.168.0.201:8890";
string apiKey = "bfaf5028e30e4ab49e60546b16dac176";

if (args.Length > 0)
{
    baseUrl = args[0];
}
if (args.Length > 1)
{
    apiKey = args[1];
}

Console.WriteLine($"目标地址: {baseUrl}");
Console.WriteLine($"API Key: {apiKey}");
Console.WriteLine();

using var client = new HttpClient();
client.Timeout = TimeSpan.FromSeconds(10);
client.DefaultRequestHeaders.Add("X-Api-Key", apiKey);

// 测试1: 直接用 TCP 连接测试端口是否可达
Console.WriteLine("[1] 测试 TCP 端口连接...");
try
{
    var uri = new Uri(baseUrl);
    using var tcp = new System.Net.Sockets.TcpClient();
    await tcp.ConnectAsync(uri.Host, uri.Port);
    Console.WriteLine($"    ✓ TCP 连接成功: {uri.Host}:{uri.Port}");
    tcp.Close();
}
catch (Exception ex)
{
    Console.WriteLine($"    ✗ TCP 连接失败: {ex.Message}");
    Console.WriteLine("    → 请检查防火墙是否放行了该端口");
    Console.WriteLine("按回车键退出...");
    Console.ReadLine();
    return;
}

// 测试2: 发送 GET /api/roles
Console.WriteLine();
Console.WriteLine("[2] GET /api/roles ...");
try
{
    var response = await client.GetAsync($"{baseUrl}/api/roles");
    Console.WriteLine($"    状态码: {(int)response.StatusCode} {response.StatusCode}");
    string body = await response.Content.ReadAsStringAsync();
    Console.WriteLine($"    响应: {body}");
}
catch (Exception ex)
{
    Console.WriteLine($"    ✗ 请求失败: {ex.Message}");
    if (ex.InnerException != null)
    {
        Console.WriteLine($"    内部异常: {ex.InnerException.Message}");
    }
}

// 测试3: 发送 GET /api/users
Console.WriteLine();
Console.WriteLine("[3] GET /api/users ...");
try
{
    var response = await client.GetAsync($"{baseUrl}/api/users");
    Console.WriteLine($"    状态码: {(int)response.StatusCode} {response.StatusCode}");
    string body = await response.Content.ReadAsStringAsync();
    Console.WriteLine($"    响应: {body}");
}
catch (Exception ex)
{
    Console.WriteLine($"    ✗ 请求失败: {ex.Message}");
}

// 测试4: 发送 GET /api/permissions
Console.WriteLine();
Console.WriteLine("[4] GET /api/permissions ...");
try
{
    var response = await client.GetAsync($"{baseUrl}/api/permissions");
    Console.WriteLine($"    状态码: {(int)response.StatusCode} {response.StatusCode}");
    string body = await response.Content.ReadAsStringAsync();
    Console.WriteLine($"    响应: {body}");
}
catch (Exception ex)
{
    Console.WriteLine($"    ✗ 请求失败: {ex.Message}");
}

Console.WriteLine();
Console.WriteLine("=== 测试完成，按回车键退出 ===");
Console.ReadLine();
