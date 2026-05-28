using SqlSugar;

namespace PlcCommunication.Models
{
    [SugarTable("RemoteWriteLogs")]
    public class RemoteWriteLog
    {
        [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
        public long Id { get; set; }

        [SugarColumn(Length = 20, IsNullable = false)]
        public string Source { get; set; } = string.Empty;

        [SugarColumn(Length = 200, IsNullable = true)]
        public string? ClientId { get; set; }

        [SugarColumn(Length = 200, IsNullable = false)]
        public string StationName { get; set; } = string.Empty;

        [SugarColumn(Length = 500, IsNullable = false)]
        public string VariableName { get; set; } = string.Empty;

        [SugarColumn(Length = 50, IsNullable = true)]
        public string? DataType { get; set; }

        [SugarColumn(Length = 500, IsNullable = true)]
        public string? WriteValue { get; set; }

        public bool IsSuccess { get; set; }

        [SugarColumn(Length = 500, IsNullable = true)]
        public string? ResultMessage { get; set; }

        [SugarColumn(Length = 100, IsNullable = true)]
        public string? RequestId { get; set; }

        public DateTime CreateTime { get; set; } = DateTime.Now;
    }
}
