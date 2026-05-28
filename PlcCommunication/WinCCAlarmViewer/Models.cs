using System.Text.Json.Serialization;

namespace WinCCAlarmViewer
{
    /// <summary>
    /// WinCC 变量配置（从 appsettings.json 加载）
    /// </summary>
    public class WinccTagConfig
    {
        public string Name { get; set; } = string.Empty;
        public string DataType { get; set; } = "Real";
        public string? Remark { get; set; }
    }

    /// <summary>
    /// 应用配置（增强版，支持并行 Worker、变化检测、分块传输）
    /// </summary>
    public class AppSettings
    {
        public int TcpPort { get; set; } = 8893;
        public int CollectionIntervalMs { get; set; } = 1000;
        public int WorkerCount { get; set; } = 4;
        public bool ChangeDetection { get; set; } = true;
        public int ChunkSize { get; set; } = 1000;
        public List<WinccTagConfig> Tags { get; set; } = new();
    }

    /// <summary>
    /// WinCC 变量数据（传输用）
    /// </summary>
    public class WinccTagData
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("dataType")]
        public string DataType { get; set; } = string.Empty;

        [JsonPropertyName("value")]
        public object? Value { get; set; }

        [JsonPropertyName("remark")]
        public string Remark { get; set; } = string.Empty;
    }

    /// <summary>
    /// 数据包（服务端 → 客户端）
    /// </summary>
    public class WinccDataPacket
    {
        [JsonPropertyName("type")]
        public string Type { get; set; } = "variables";

        [JsonPropertyName("timestamp")]
        public DateTime Timestamp { get; set; } = DateTime.Now;

        [JsonPropertyName("variables")]
        public List<WinccTagData> Variables { get; set; } = new();

        [JsonPropertyName("message")]
        public string? Message { get; set; }

        [JsonPropertyName("requestId")]
        public string? RequestId { get; set; }

        [JsonPropertyName("success")]
        public bool? Success { get; set; }
    }

    /// <summary>
    /// 写入请求（客户端 → 服务端）
    /// </summary>
    public class WinccWriteRequest
    {
        [JsonPropertyName("type")]
        public string Type { get; set; } = "write";

        [JsonPropertyName("requestId")]
        public string RequestId { get; set; } = Guid.NewGuid().ToString();

        [JsonPropertyName("tagName")]
        public string TagName { get; set; } = string.Empty;

        [JsonPropertyName("value")]
        public object? Value { get; set; }
    }

    /// <summary>
    /// 变量列表请求（客户端 → 服务端，用于动态同步变量列表）
    /// </summary>
    public class WinccSyncTagsRequest
    {
        [JsonPropertyName("type")]
        public string Type { get; set; } = "syncTags";

        [JsonPropertyName("tags")]
        public List<WinccTagConfig> Tags { get; set; } = new();
    }
}
