using SqlSugar;

namespace PlcCommunication.Models
{
    /// <summary>
    /// 数据库上下文服务类
    /// </summary>
    public class DbContext
    {
        private static readonly Lazy<DbContext> _instance = new(() => new DbContext());

        /// <summary>
        /// 单例实例
        /// </summary>
        public static DbContext Instance => _instance.Value;

        /// <summary>
        /// SqlSugar客户端
        /// </summary>
        public SqlSugarClient Db { get; }

        private DbContext()
        {
            var dbPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PlcCommunication.db");

            Db = new SqlSugarClient(new ConnectionConfig
            {
                ConnectionString = $"Data Source={dbPath};",
                DbType = DbType.Sqlite,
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
            // 自动创建或更新表结构（SetStringDefaultLength设置默认字符串长度）
            Db.CodeFirst.SetStringDefaultLength(100).InitTables<Project, PlcConnection, Variable, WinccDeviceConfig, WinccVariable>();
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

        #endregion
    }
}
