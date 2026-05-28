using SqlSugar;

namespace PlcCommunication.Models
{
    /// <summary>
    /// WinCC 操作员消息实体（对应 SQL Server WinCC_OperatorMessages 表）
    /// </summary>
    [SugarTable("WinCC_OperatorMessages")]
    public class OperatorMessage
    {
        [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
        public long Id { get; set; }

        public long Counter { get; set; }

        public int? MsgNr { get; set; }

        public int? State { get; set; }

        [SugarColumn(ColumnName = "DateTime")]
        public DateTime? MsgDateTime { get; set; }

        public int? Ms { get; set; }

        [SugarColumn(Length = 500, IsNullable = true)]
        public string? Text1 { get; set; }

        [SugarColumn(Length = 500, IsNullable = true)]
        public string? Text2 { get; set; }

        [SugarColumn(Length = 500, IsNullable = true)]
        public string? Text3 { get; set; }

        [SugarColumn(Length = 200, IsNullable = true)]
        public string? Classname { get; set; }

        [SugarColumn(Length = 200, IsNullable = true)]
        public string? Typename { get; set; }

        public int? AlarmTag { get; set; }

        public int? Priority { get; set; }

        [SugarColumn(Length = 100, IsNullable = true)]
        public string? Servername { get; set; }

        public DateTime? SyncTime { get; set; }

        [SugarColumn(IsIgnore = true)]
        public string StateText => State switch
        {
            1 => "产生",
            2 => "消失",
            3 => "已确认",
            _ => State?.ToString() ?? "",
        };
    }
}
