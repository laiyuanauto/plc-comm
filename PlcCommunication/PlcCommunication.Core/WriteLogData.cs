namespace PlcCommunication.Core
{
    public class WriteLogData
    {
        public string Source { get; set; } = string.Empty;

        public string? ClientId { get; set; }

        public string StationName { get; set; } = string.Empty;

        public string VariableName { get; set; } = string.Empty;

        public string? DataType { get; set; }

        public string? WriteValue { get; set; }

        public bool IsSuccess { get; set; }

        public string? ResultMessage { get; set; }

        public string? RequestId { get; set; }

        public DateTime Timestamp { get; set; } = DateTime.Now;
    }
}
