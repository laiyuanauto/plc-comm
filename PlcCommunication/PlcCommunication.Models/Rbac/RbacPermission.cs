using SqlSugar;

namespace PlcCommunication.Models.Rbac
{
    [SugarTable("RbacPermissions")]
    public class RbacPermission
    {
        [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
        public int Id { get; set; }

        [SugarColumn(Length = 100, IsNullable = false)]
        public string PermissionCode { get; set; } = string.Empty;

        [SugarColumn(Length = 200, IsNullable = false)]
        public string PermissionName { get; set; } = string.Empty;

        [SugarColumn(Length = 50, IsNullable = true)]
        public string? ResourceType { get; set; }

        public DateTime CreateTime { get; set; } = DateTime.Now;
    }
}
