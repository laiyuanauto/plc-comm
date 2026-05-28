using SqlSugar;

namespace PlcCommunication.Models.Rbac
{
    [SugarTable("RbacRoles")]
    public class RbacRole
    {
        [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
        public int Id { get; set; }

        [SugarColumn(Length = 100, IsNullable = false)]
        public string RoleName { get; set; } = string.Empty;

        [SugarColumn(Length = 500, IsNullable = true)]
        public string? Description { get; set; }

        public DateTime CreateTime { get; set; } = DateTime.Now;

        [SugarColumn(IsNullable = true)]
        public DateTime? UpdateTime { get; set; }
    }
}
