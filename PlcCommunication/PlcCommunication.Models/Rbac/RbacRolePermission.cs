using SqlSugar;

namespace PlcCommunication.Models.Rbac
{
    [SugarTable("RbacRolePermissions")]
    public class RbacRolePermission
    {
        [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
        public int Id { get; set; }

        public int RoleId { get; set; }

        public int PermissionId { get; set; }

        public DateTime CreateTime { get; set; } = DateTime.Now;
    }
}
