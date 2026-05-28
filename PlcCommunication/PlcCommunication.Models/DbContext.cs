using System.Text.RegularExpressions;
using PlcCommunication.Models.Rbac;
using SqlSugar;

namespace PlcCommunication.Models
{
    /// <summary>
    /// 数据库上下文服务类
    /// </summary>
    public class DbContext
    {
        private static readonly Lazy<DbContext> _instance = new(() => new DbContext());

        private readonly Dictionary<string, SqlSugarClient> _winccDbClients = new();
        private readonly object _winccDbLock = new();

        /// <summary>
        /// 单例实例
        /// </summary>
        public static DbContext Instance => _instance.Value;

        /// <summary>
        /// SqlSugar客户端（主数据库 Collection，线程安全）
        /// </summary>
        public SqlSugarScope Db { get; }

        /// <summary>
        /// 获取指定数据库名的 WinCC SQL Server 客户端
        /// </summary>
        public SqlSugarClient GetWinccDbClient(string databaseName)
        {
            if (string.IsNullOrWhiteSpace(databaseName))
                databaseName = "WinccData";

            if (!Regex.IsMatch(databaseName, @"^[a-zA-Z0-9_]+$"))
                throw new ArgumentException("无效的数据库名: " + databaseName);

            lock (_winccDbLock)
            {
                if (_winccDbClients.TryGetValue(databaseName, out var existing))
                    return existing;

                var client = new SqlSugarClient(new ConnectionConfig
                {
                    ConnectionString = $"Server=.;Database={databaseName};User Id=sa;Password=123456;TrustServerCertificate=true;",
                    DbType = DbType.SqlServer,
                    IsAutoCloseConnection = true,
                    InitKeyType = InitKeyType.Attribute
                });

                _winccDbClients[databaseName] = client;
                return client;
            }
        }

        private DbContext()
        {
            Db = new SqlSugarScope(new ConnectionConfig
            {
                ConnectionString = "Server=.;Database=Collection;User Id=sa;Password=123456;TrustServerCertificate=true;",
                DbType = DbType.SqlServer,
                IsAutoCloseConnection = true,
                InitKeyType = InitKeyType.Attribute
            });

            // 初始化数据库表
            InitTables();
        }

        /// <summary>
        /// 初始化数据库表
        /// </summary>
        private void InitTables()
        {
            var codeFirst = Db.CodeFirst.SetStringDefaultLength(100);
            codeFirst.InitTables<Project, PlcConnection, Variable, WinccDeviceConfig, WinccVariable>();
            codeFirst.InitTables<RbacUser, RbacRole, RbacUserRole, RbacPermission, RbacRolePermission>();
            codeFirst.InitTables<RbacResourceAuthorization, RbacApiKey, RbacOperationLog>();
            codeFirst.InitTables<RemoteWriteLog>();

            SeedRbacData();
            SeedDefaultAdminIfNeeded();
            EnsureDefaultAdminApiKey();
        }

        /// <summary>
        /// 初始化RBAC种子数据（权限、角色、角色权限关联、默认API密钥）
        /// </summary>
        private void SeedRbacData()
        {
            if (Db.Queryable<RbacPermission>().Count() > 0)
                return;

            // 创建7个基础权限
            var permissions = new List<RbacPermission>
            {
                new() { PermissionCode = "plc:read", PermissionName = "读取PLC数据", ResourceType = "plc" },
                new() { PermissionCode = "plc:write", PermissionName = "写入PLC数据", ResourceType = "plc" },
                new() { PermissionCode = "plc:control", PermissionName = "控制PLC设备", ResourceType = "plc" },
                new() { PermissionCode = "config:read", PermissionName = "读取系统配置", ResourceType = "config" },
                new() { PermissionCode = "config:write", PermissionName = "修改系统配置", ResourceType = "config" },
                new() { PermissionCode = "user:manage", PermissionName = "用户管理", ResourceType = "user" },
                new() { PermissionCode = "log:read", PermissionName = "查看操作日志", ResourceType = "log" }
            };
            Db.Insertable(permissions).ExecuteCommand();

            // 创建3个角色
            var adminRole = new RbacRole { RoleName = "Administrator", Description = "系统管理员，拥有所有权限" };
            var operatorRole = new RbacRole { RoleName = "Operator", Description = "操作员，可读写控制已授权的变量" };
            var viewerRole = new RbacRole { RoleName = "Viewer", Description = "观察者，只读已授权的变量" };

            adminRole.Id = Db.Insertable(adminRole).ExecuteReturnIdentity();
            operatorRole.Id = Db.Insertable(operatorRole).ExecuteReturnIdentity();
            viewerRole.Id = Db.Insertable(viewerRole).ExecuteReturnIdentity();

            // 查询所有权限并分配
            var allPermissions = Db.Queryable<RbacPermission>().ToList();

            // Administrator 拥有所有权限
            foreach (var perm in allPermissions)
            {
                Db.Insertable(new RbacRolePermission { RoleId = adminRole.Id, PermissionId = perm.Id }).ExecuteCommand();
            }

            // Operator 拥有 plc:read, plc:write, plc:control, config:read, log:read
            foreach (var perm in allPermissions.Where(p => p.PermissionCode is "plc:read" or "plc:write" or "plc:control" or "config:read" or "log:read"))
            {
                Db.Insertable(new RbacRolePermission { RoleId = operatorRole.Id, PermissionId = perm.Id }).ExecuteCommand();
            }

            // Viewer 拥有 plc:read, config:read, log:read
            foreach (var perm in allPermissions.Where(p => p.PermissionCode is "plc:read" or "config:read" or "log:read"))
            {
                Db.Insertable(new RbacRolePermission { RoleId = viewerRole.Id, PermissionId = perm.Id }).ExecuteCommand();
            }

            // 创建默认系统API密钥
            Db.Insertable(new RbacApiKey { ApiKey = "plc2026admin", KeyName = "默认系统密钥", IsActive = true }).ExecuteCommand();
        }

        /// <summary>
        /// 初始化默认管理员用户
        /// </summary>
        private void SeedDefaultAdminIfNeeded()
        {
            if (Db.Queryable<RbacUser>().Count() > 0)
                return;

            var adminRole = Db.Queryable<RbacRole>().Where(r => r.RoleName == "Administrator").First();
            if (adminRole == null) return;

            var adminUser = new RbacUser
            {
                ExternalUserId = "saituo",
                UserName = "赛拓管理员",
                IsActive = true,
                CreateTime = DateTime.Now
            };
            int userId = Db.Insertable(adminUser).ExecuteReturnIdentity();

            Db.Insertable(new RbacUserRole { UserId = userId, RoleId = adminRole.Id }).ExecuteCommand();

            Db.Insertable(new RbacApiKey { ApiKey = "plc2026admin", KeyName = "默认管理员密钥", UserId = userId, IsActive = true }).ExecuteCommand();
        }

        /// <summary>
        /// 确保默认管理员密钥存在且为固定值
        /// </summary>
        private void EnsureDefaultAdminApiKey()
        {
            // 确保三个默认账户存在
            EnsureDefaultUser("saituo", "赛拓管理员", "Administrator", "plc2026admin");
            EnsureDefaultUser("operator", "默认操作员", "Operator", "plc2026oper");
            EnsureDefaultUser("viewer", "默认观察者", "Viewer", "plc2026view");
        }

        /// <summary>
        /// 确保指定默认用户和密钥存在
        /// </summary>
        private void EnsureDefaultUser(string externalUserId, string userName, string roleName, string apiKey)
        {
            var user = Db.Queryable<RbacUser>().Where(u => u.ExternalUserId == externalUserId).First();
            if (user == null)
            {
                var role = Db.Queryable<RbacRole>().Where(r => r.RoleName == roleName).First();
                if (role == null) return;

                user = new RbacUser
                {
                    ExternalUserId = externalUserId,
                    UserName = userName,
                    IsActive = true,
                    CreateTime = DateTime.Now
                };
                user.Id = Db.Insertable(user).ExecuteReturnIdentity();
                Db.Insertable(new RbacUserRole { UserId = user.Id, RoleId = role.Id }).ExecuteCommand();
            }

            var existing = Db.Queryable<RbacApiKey>().Where(k => k.ApiKey == apiKey).First();
            if (existing == null)
            {
                Db.Insertable(new RbacApiKey { ApiKey = apiKey, KeyName = $"默认{userName}密钥", UserId = user.Id, IsActive = true }).ExecuteCommand();
            }
        }

        #region 项目操作

        /// <summary>
        /// 获取所有项目
        /// </summary>
        public List<Project> GetAllProjects()
        {
            return Db.Queryable<Project>().ToList();
        }

        /// <summary>
        /// 根据项目名获取项目
        /// </summary>
        public Project? GetProjectByName(string projectName)
        {
            return Db.Queryable<Project>()
                .Where(p => p.ProjectName == projectName)
                .First();
        }

        /// <summary>
        /// 添加项目
        /// </summary>
        public int AddProject(Project project)
        {
            project.CreateTime = DateTime.Now;
            return Db.Insertable(project).ExecuteReturnIdentity();
        }

        /// <summary>
        /// 更新项目
        /// </summary>
        public bool UpdateProject(Project project)
        {
            project.UpdateTime = DateTime.Now;
            return Db.Updateable(project).ExecuteCommand() > 0;
        }

        /// <summary>
        /// 删除项目
        /// </summary>
        public bool DeleteProject(int id)
        {
            // 先删除项目下的所有PLC连接及其变量
            var plcConnections = Db.Queryable<PlcConnection>().Where(p => p.ProjectId == id).ToList();
            foreach (var plc in plcConnections)
            {
                Db.Deleteable<Variable>().Where(v => v.PlcStationName == plc.StationName).ExecuteCommand();
            }
            Db.Deleteable<PlcConnection>().Where(p => p.ProjectId == id).ExecuteCommand();

            // 删除项目下的所有WinCC设备配置及其变量
            var winccDevices = Db.Queryable<WinccDeviceConfig>().Where(d => d.ProjectId == id).ToList();
            foreach (var device in winccDevices)
            {
                Db.Deleteable<WinccVariable>().Where(v => v.DeviceConfigId == device.Id).ExecuteCommand();
            }
            Db.Deleteable<WinccDeviceConfig>().Where(d => d.ProjectId == id).ExecuteCommand();

            return Db.Deleteable<Project>().Where(p => p.Id == id).ExecuteCommand() > 0;
        }

        #endregion

        #region PLC连接操作

        /// <summary>
        /// 获取所有PLC连接
        /// </summary>
        public List<PlcConnection> GetAllPlcConnections()
        {
            return Db.Queryable<PlcConnection>().ToList();
        }

        /// <summary>
        /// 根据项目ID获取PLC连接
        /// </summary>
        public List<PlcConnection> GetPlcConnectionsByProjectId(int projectId)
        {
            return Db.Queryable<PlcConnection>()
                .Where(p => p.ProjectId == projectId)
                .ToList();
        }

        /// <summary>
        /// 根据站点名获取PLC连接
        /// </summary>
        public PlcConnection? GetPlcConnectionByStationName(string stationName)
        {
            return Db.Queryable<PlcConnection>()
                .Where(p => p.StationName == stationName)
                .First();
        }

        /// <summary>
        /// 添加PLC连接
        /// </summary>
        public int AddPlcConnection(PlcConnection plcConnection)
        {
            plcConnection.CreateTime = DateTime.Now;
            return Db.Insertable(plcConnection).ExecuteReturnIdentity();
        }

        /// <summary>
        /// 更新PLC连接
        /// </summary>
        public bool UpdatePlcConnection(PlcConnection plcConnection)
        {
            plcConnection.UpdateTime = DateTime.Now;
            return Db.Updateable(plcConnection).ExecuteCommand() > 0;
        }

        /// <summary>
        /// 删除PLC连接
        /// </summary>
        public bool DeletePlcConnection(int id)
        {
            // 先获取站点名
            var plc = Db.Queryable<PlcConnection>().Where(p => p.Id == id).First();
            if (plc != null)
            {
                // 删除关联的变量
                Db.Deleteable<Variable>().Where(v => v.PlcStationName == plc.StationName).ExecuteCommand();
            }

            return Db.Deleteable<PlcConnection>().Where(p => p.Id == id).ExecuteCommand() > 0;
        }

        /// <summary>
        /// 根据站点名删除PLC连接
        /// </summary>
        public bool DeletePlcConnectionByStationName(string stationName)
        {
            // 同时删除关联的变量
            Db.Deleteable<Variable>().Where(v => v.PlcStationName == stationName).ExecuteCommand();
            return Db.Deleteable<PlcConnection>().Where(p => p.StationName == stationName).ExecuteCommand() > 0;
        }

        #endregion

        #region 变量操作

        /// <summary>
        /// 获取指定PLC站点的所有变量
        /// </summary>
        public List<Variable> GetVariablesByStationName(string stationName)
        {
            return Db.Queryable<Variable>()
                .Where(v => v.PlcStationName == stationName)
                .ToList();
        }

        /// <summary>
        /// 获取所有变量
        /// </summary>
        public List<Variable> GetAllVariables()
        {
            return Db.Queryable<Variable>().ToList();
        }

        /// <summary>
        /// 添加变量
        /// </summary>
        public int AddVariable(Variable variable)
        {
            variable.CreateTime = DateTime.Now;
            return Db.Insertable(variable).ExecuteReturnIdentity();
        }

        /// <summary>
        /// 更新变量
        /// </summary>
        public bool UpdateVariable(Variable variable)
        {
            variable.UpdateTime = DateTime.Now;
            return Db.Updateable(variable).ExecuteCommand() > 0;
        }

        /// <summary>
        /// 删除变量
        /// </summary>
        public bool DeleteVariable(int id)
        {
            return Db.Deleteable<Variable>().Where(v => v.Id == id).ExecuteCommand() > 0;
        }

        #endregion

        #region WinCC设备配置操作

        public List<WinccDeviceConfig> GetAllWinccDeviceConfigs()
        {
            return Db.Queryable<WinccDeviceConfig>().ToList();
        }

        public List<WinccDeviceConfig> GetWinccDeviceConfigsByProjectId(int projectId)
        {
            return Db.Queryable<WinccDeviceConfig>().Where(d => d.ProjectId == projectId).ToList();
        }

        public int AddWinccDeviceConfig(WinccDeviceConfig config)
        {
            config.CreateTime = DateTime.Now;
            return Db.Insertable(config).ExecuteReturnIdentity();
        }

        public bool UpdateWinccDeviceConfig(WinccDeviceConfig config)
        {
            config.UpdateTime = DateTime.Now;
            return Db.Updateable(config).ExecuteCommand() > 0;
        }

        public bool DeleteWinccDeviceConfig(int id)
        {
            Db.Deleteable<WinccVariable>().Where(v => v.DeviceConfigId == id).ExecuteCommand();
            return Db.Deleteable<WinccDeviceConfig>().Where(d => d.Id == id).ExecuteCommand() > 0;
        }

        #endregion

        #region WinCC变量操作

        public List<WinccVariable> GetWinccVariablesByDeviceConfigId(int deviceConfigId)
        {
            return Db.Queryable<WinccVariable>().Where(v => v.DeviceConfigId == deviceConfigId).ToList();
        }

        public int AddWinccVariable(WinccVariable variable)
        {
            variable.CreateTime = DateTime.Now;
            return Db.Insertable(variable).ExecuteReturnIdentity();
        }

        public bool UpdateWinccVariable(WinccVariable variable)
        {
            variable.UpdateTime = DateTime.Now;
            return Db.Updateable(variable).ExecuteCommand() > 0;
        }

        public bool DeleteWinccVariable(int id)
        {
            return Db.Deleteable<WinccVariable>().Where(v => v.Id == id).ExecuteCommand() > 0;
        }

        public int DeleteWinccVariablesByDeviceConfigId(int deviceConfigId)
        {
            return Db.Deleteable<WinccVariable>().Where(v => v.DeviceConfigId == deviceConfigId).ExecuteCommand();
        }

        #endregion

        #region 操作员消息操作

        public List<OperatorMessage> GetAllOperatorMessages(string databaseName)
        {
            return GetWinccDbClient(databaseName).Queryable<OperatorMessage>()
                .OrderBy(m => m.MsgDateTime, OrderByType.Desc).ToList();
        }

        public List<OperatorMessage> GetOperatorMessagesByDateRange(DateTime start, DateTime end, string databaseName)
        {
            return GetWinccDbClient(databaseName).Queryable<OperatorMessage>()
                .Where(m => m.MsgDateTime >= start && m.MsgDateTime <= end)
                .OrderBy(m => m.MsgDateTime, OrderByType.Desc).ToList();
        }

        public List<OperatorMessage> GetOperatorMessagesAfterTime(DateTime afterTime, string databaseName)
        {
            return GetWinccDbClient(databaseName).Queryable<OperatorMessage>()
                .Where(m => m.MsgDateTime > afterTime)
                .OrderBy(m => m.MsgDateTime, OrderByType.Asc).ToList();
        }

        #endregion

        #region RBAC用户操作

        public RbacUser? GetRbacUserByExternalId(string externalUserId)
        {
            return Db.Queryable<RbacUser>().Where(u => u.ExternalUserId == externalUserId).First();
        }

        public RbacUser? GetRbacUserById(int id)
        {
            return Db.Queryable<RbacUser>().Where(u => u.Id == id).First();
        }

        public List<RbacUser> GetAllRbacUsers()
        {
            return Db.Queryable<RbacUser>().ToList();
        }

        public int AddOrUpdateRbacUser(RbacUser user)
        {
            var existing = Db.Queryable<RbacUser>().Where(u => u.ExternalUserId == user.ExternalUserId).First();
            if (existing != null)
            {
                existing.UserName = user.UserName;
                existing.IsActive = user.IsActive;
                existing.UpdateTime = DateTime.Now;
                Db.Updateable(existing).ExecuteCommand();
                return existing.Id;
            }
            user.CreateTime = DateTime.Now;
            return Db.Insertable(user).ExecuteReturnIdentity();
        }

        #endregion

        #region RBAC角色操作

        public List<RbacRole> GetAllRbacRoles()
        {
            return Db.Queryable<RbacRole>().ToList();
        }

        public int AddRbacRole(RbacRole role)
        {
            role.CreateTime = DateTime.Now;
            return Db.Insertable(role).ExecuteReturnIdentity();
        }

        public bool UpdateRbacRole(RbacRole role)
        {
            role.UpdateTime = DateTime.Now;
            return Db.Updateable(role).ExecuteCommand() > 0;
        }

        public List<RbacRole> GetUserRoles(int userId)
        {
            var roleIds = Db.Queryable<RbacUserRole>().Where(ur => ur.UserId == userId).Select(ur => ur.RoleId).ToList();
            if (roleIds.Count == 0) return new List<RbacRole>();
            return Db.Queryable<RbacRole>().Where(r => roleIds.Contains(r.Id)).ToList();
        }

        public void AssignUserRoles(int userId, List<int> roleIds)
        {
            Db.Deleteable<RbacUserRole>().Where(ur => ur.UserId == userId).ExecuteCommand();
            foreach (var roleId in roleIds)
            {
                Db.Insertable(new RbacUserRole { UserId = userId, RoleId = roleId }).ExecuteCommand();
            }
        }

        #endregion

        #region RBAC权限操作

        public List<RbacPermission> GetAllRbacPermissions()
        {
            return Db.Queryable<RbacPermission>().ToList();
        }

        public List<RbacPermission> GetRolePermissions(int roleId)
        {
            var permIds = Db.Queryable<RbacRolePermission>().Where(rp => rp.RoleId == roleId).Select(rp => rp.PermissionId).ToList();
            if (permIds.Count == 0) return new List<RbacPermission>();
            return Db.Queryable<RbacPermission>().Where(p => permIds.Contains(p.Id)).ToList();
        }

        public void SetRolePermissions(int roleId, List<int> permissionIds)
        {
            Db.Deleteable<RbacRolePermission>().Where(rp => rp.RoleId == roleId).ExecuteCommand();
            foreach (var permissionId in permissionIds)
            {
                Db.Insertable(new RbacRolePermission { RoleId = roleId, PermissionId = permissionId }).ExecuteCommand();
            }
        }

        #endregion

        #region RBAC资源授权操作

        public int AddResourceAuthorization(RbacResourceAuthorization auth)
        {
            auth.CreateTime = DateTime.Now;
            return Db.Insertable(auth).ExecuteReturnIdentity();
        }

        public bool RemoveResourceAuthorization(int id)
        {
            return Db.Deleteable<RbacResourceAuthorization>().Where(a => a.Id == id).ExecuteCommand() > 0;
        }

        public List<RbacResourceAuthorization> GetRoleAuthorizations(int roleId)
        {
            return Db.Queryable<RbacResourceAuthorization>().Where(a => a.RoleId == roleId).ToList();
        }

        #endregion

        #region RBAC权限检查

        public bool CheckPermission(string externalUserId, string permissionCode, string? resourceType = null, string? resourceId = null)
        {
            var user = Db.Queryable<RbacUser>().Where(u => u.ExternalUserId == externalUserId && u.IsActive).First();
            if (user == null) return false;

            var roleIds = Db.Queryable<RbacUserRole>().Where(ur => ur.UserId == user.Id).Select(ur => ur.RoleId).ToList();
            if (roleIds.Count == 0) return false;

            // Administrator 拥有所有权限
            if (Db.Queryable<RbacRole>().Where(r => roleIds.Contains(r.Id) && r.RoleName == "Administrator").Any())
                return true;

            // 检查功能权限
            if (!Db.Queryable<RbacRolePermission>()
                .InnerJoin<RbacPermission>((rp, p) => rp.PermissionId == p.Id)
                .Where((rp, p) => roleIds.Contains(rp.RoleId) && p.PermissionCode == permissionCode)
                .Any())
                return false;

            // 检查资源授权
            if (!string.IsNullOrEmpty(resourceType) && !string.IsNullOrEmpty(resourceId))
            {
                return Db.Queryable<RbacResourceAuthorization>()
                    .Where(ra => roleIds.Contains(ra.RoleId) && ra.ResourceType == resourceType && (ra.ResourceId == resourceId || ra.ResourceId == "*"))
                    .Any();
            }

            return true;
        }

        public (bool allowed, RbacUser? user, List<string> roles) CheckPermissionDetail(string externalUserId, string permissionCode, string? resourceType = null, string? resourceId = null)
        {
            var user = Db.Queryable<RbacUser>().Where(u => u.ExternalUserId == externalUserId && u.IsActive).First();
            if (user == null)
                return (false, null, new List<string>());

            var roleNames = GetUserRoles(user.Id).Select(r => r.RoleName).ToList();
            return (CheckPermission(externalUserId, permissionCode, resourceType, resourceId), user, roleNames);
        }

        #endregion

        #region RBAC API密钥操作

        public RbacApiKey? ValidateApiKey(string apiKey)
        {
            return Db.Queryable<RbacApiKey>()
                .Where(k => k.ApiKey == apiKey && k.IsActive && (k.ExpiresAt == null || k.ExpiresAt > DateTime.Now))
                .First();
        }

        public List<RbacApiKey> GetAllRbacApiKeys()
        {
            return Db.Queryable<RbacApiKey>().ToList();
        }

        public int AddRbacApiKey(RbacApiKey key)
        {
            key.CreateTime = DateTime.Now;
            return Db.Insertable(key).ExecuteReturnIdentity();
        }

        public bool UpdateRbacApiKeyStatus(int id, bool isActive)
        {
            return Db.Updateable<RbacApiKey>()
                .SetColumns(k => k.IsActive == isActive)
                .Where(k => k.Id == id)
                .ExecuteCommand() > 0;
        }

        public bool DeleteRbacApiKey(int id)
        {
            return Db.Deleteable<RbacApiKey>().Where(k => k.Id == id).ExecuteCommand() > 0;
        }

        #endregion

        #region RBAC操作日志

        public long AddOperationLog(RbacOperationLog log)
        {
            log.CreateTime = DateTime.Now;
            return Db.Insertable(log).ExecuteReturnSnowflakeId();
        }

        public (List<RbacOperationLog> data, int total) GetOperationLogs(DateTime? startTime, DateTime? endTime, int? userId, int page = 1, int pageSize = 50)
        {
            int totalNumber = 0;
            var query = Db.Queryable<RbacOperationLog>();

            if (startTime.HasValue)
                query = query.Where(l => l.CreateTime >= startTime.Value);
            if (endTime.HasValue)
                query = query.Where(l => l.CreateTime <= endTime.Value);
            if (userId.HasValue)
                query = query.Where(l => l.UserId == userId.Value);

            var data = query.OrderBy(l => l.CreateTime, OrderByType.Desc).ToPageList(page, pageSize, ref totalNumber);
            return (data, totalNumber);
        }

        #endregion

        #region 远程写入日志

        public void AddRemoteWriteLog(RemoteWriteLog log)
        {
            log.CreateTime = DateTime.Now;
            Db.Insertable(log).ExecuteCommand();
        }

        public (List<RemoteWriteLog> data, int total) GetRemoteWriteLogs(DateTime? startTime, DateTime? endTime, string? source, string? stationName, bool? isSuccess, int page = 1, int pageSize = 50)
        {
            var query = Db.Queryable<RemoteWriteLog>();

            if (startTime.HasValue)
                query = query.Where(l => l.CreateTime >= startTime.Value);
            if (endTime.HasValue)
                query = query.Where(l => l.CreateTime <= endTime.Value);
            if (!string.IsNullOrEmpty(source))
                query = query.Where(l => l.Source == source);
            if (!string.IsNullOrEmpty(stationName))
                query = query.Where(l => l.StationName == stationName);
            if (isSuccess.HasValue)
                query = query.Where(l => l.IsSuccess == isSuccess.Value);

            int total = query.Count();
            var data = query.OrderBy(l => l.CreateTime, OrderByType.Desc).Skip((page - 1) * pageSize).Take(pageSize).ToList();
            return (data, total);
        }

        #endregion
    }
}
