using SqlSugar;

namespace PlcCommunication.Models.Rbac
{
    [SugarTable("RbacResourceAuthorizations")]
    public class RbacResourceAuthorization
    {
        [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
        public int Id { get; set; }

        public int RoleId { get; set; }

        [SugarColumn(Length = 50, IsNullable = false)]
        public string ResourceType { get; set; } = string.Empty;

        [SugarColumn(Length = 200, IsNullable = false)]
        public string ResourceId { get; set; } = string.Empty;

        public DateTime CreateTime { get; set; } = DateTime.Now;
    }
}
