using SqlSugar;

namespace PlcCommunication.Models.Rbac
{
    [SugarTable("RbacApiKeys")]
    public class RbacApiKey
    {
        [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
        public int Id { get; set; }

        [SugarColumn(Length = 100, IsNullable = false)]
        public string ApiKey { get; set; } = Guid.NewGuid().ToString("N");

        [SugarColumn(Length = 200, IsNullable = false)]
        public string KeyName { get; set; } = string.Empty;

        [SugarColumn(IsNullable = true)]
        public int? UserId { get; set; }

        public bool IsActive { get; set; } = true;

        [SugarColumn(IsNullable = true)]
        public DateTime? ExpiresAt { get; set; }

        public DateTime CreateTime { get; set; } = DateTime.Now;
    }
}
