using SqlSugar;

namespace PlcCommunication.Models.Rbac
{
    [SugarTable("RbacOperationLogs")]
    public class RbacOperationLog
    {
        [SugarColumn(IsPrimaryKey = true)]
        public long Id { get; set; }

        public int UserId { get; set; }

        [SugarColumn(Length = 100, IsNullable = true)]
        public string? UserName { get; set; }

        [SugarColumn(Length = 50, IsNullable = false)]
        public string OperationType { get; set; } = string.Empty;

        [SugarColumn(Length = 50, IsNullable = true)]
        public string? ResourceType { get; set; }

        [SugarColumn(Length = 200, IsNullable = true)]
        public string? ResourceId { get; set; }

        [SugarColumn(Length = 1000, IsNullable = true)]
        public string? Description { get; set; }

        public bool IsSuccess { get; set; }

        [SugarColumn(Length = 500, IsNullable = true)]
        public string? FailReason { get; set; }

        [SugarColumn(Length = 50, IsNullable = true)]
        public string? ClientIp { get; set; }

        public DateTime CreateTime { get; set; } = DateTime.Now;
    }
}
