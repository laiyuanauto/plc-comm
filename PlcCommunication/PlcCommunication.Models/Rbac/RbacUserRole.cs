using SqlSugar;

namespace PlcCommunication.Models.Rbac
{
    [SugarTable("RbacUserRoles")]
    public class RbacUserRole
    {
        [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
        public int Id { get; set; }

        public int UserId { get; set; }

        public int RoleId { get; set; }

        public DateTime CreateTime { get; set; } = DateTime.Now;
    }
}
