namespace PlcCommunication.Core
{
    /// <summary>
    /// WinCC 操作员消息数据模型（用于 MQTT 转发）
    /// </summary>
    public class OperatorMessageData
    {
        public long Id { get; set; }
        public long Counter { get; set; }
        public int? MsgNr { get; set; }
        public int? State { get; set; }
        public string StateText { get; set; } = string.Empty;
        public DateTime? DateTime { get; set; }
        public string? Text1 { get; set; }
        public string? Text2 { get; set; }
        public string? Text3 { get; set; }
        public string? Classname { get; set; }
        public string? Typename { get; set; }
        public int? Priority { get; set; }
    }

    /// <summary>
    /// MQTT 操作员消息数据包
    /// </summary>
    public class MqttOperatorMessagePacket
    {
        public DateTime Timestamp { get; set; } = System.DateTime.Now;
        public List<OperatorMessageData> Messages { get; set; } = new();
    }
}
