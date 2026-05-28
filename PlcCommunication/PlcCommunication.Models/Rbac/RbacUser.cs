using SqlSugar;

namespace PlcCommunication.Models.Rbac
{
    [SugarTable("RbacUsers")]
    public class RbacUser
    {
        [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
        public int Id { get; set; }

        [SugarColumn(Length = 200, IsNullable = false)]
        public string ExternalUserId { get; set; } = string.Empty;

        [SugarColumn(Length = 100, IsNullable = false)]
        public string UserName { get; set; } = string.Empty;

        public bool IsActive { get; set; } = true;

        public DateTime CreateTime { get; set; } = DateTime.Now;

        [SugarColumn(IsNullable = true)]
        public DateTime? UpdateTime { get; set; }
    }
}
