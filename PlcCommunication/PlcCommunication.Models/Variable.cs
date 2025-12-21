using System.ComponentModel;
using System.Runtime.CompilerServices;
using PlcCommunication.Core;
using SqlSugar;

namespace PlcCommunication.Models
{
    /// <summary>
    /// PLC变量实体类（用于数据库存储）
    /// </summary>
    [SugarTable("Variables")]
    public class Variable : INotifyPropertyChanged
    {
        private int _id;
        private string _variableName = string.Empty;
        private string _variableAddress = string.Empty;
        private PlcDataType _variableType = PlcDataType.Bit;
        private bool _isArchived;
        private bool _isRecordOperation;
        private string _plcStationName = string.Empty;
        private string? _remark;
        private object? _currentValue;
        private string? _lastError;

        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
                return false;
            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        /// <summary>
        /// 主键ID
        /// </summary>
        [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
        public int Id
        {
            get => _id;
            set => SetProperty(ref _id, value);
        }

        /// <summary>
        /// 变量名
        /// </summary>
        [SugarColumn(Length = 100, IsNullable = false)]
        public string VariableName
        {
            get => _variableName;
            set => SetProperty(ref _variableName, value);
        }

        /// <summary>
        /// 变量地址（如：M0.0, DB1.DBX0.0, MW0等）
        /// </summary>
        [SugarColumn(Length = 100, IsNullable = false)]
        public string VariableAddress
        {
            get => _variableAddress;
            set => SetProperty(ref _variableAddress, value);
        }

        /// <summary>
        /// 变量类型
        /// </summary>
        public PlcDataType VariableType
        {
            get => _variableType;
            set => SetProperty(ref _variableType, value);
        }

        /// <summary>
        /// 是否归档
        /// </summary>
        public bool IsArchived
        {
            get => _isArchived;
            set => SetProperty(ref _isArchived, value);
        }

        /// <summary>
        /// 是否记录操作
        /// </summary>
        public bool IsRecordOperation
        {
            get => _isRecordOperation;
            set => SetProperty(ref _isRecordOperation, value);
        }

        /// <summary>
        /// 归属PLC站点名
        /// </summary>
        [SugarColumn(Length = 100, IsNullable = false)]
        public string PlcStationName
        {
            get => _plcStationName;
            set => SetProperty(ref _plcStationName, value);
        }

        /// <summary>
        /// 创建时间
        /// </summary>
        public DateTime CreateTime { get; set; } = DateTime.Now;

        /// <summary>
        /// 更新时间
        /// </summary>
        [SugarColumn(IsNullable = true)]
        public DateTime? UpdateTime { get; set; }

        /// <summary>
        /// 备注
        /// </summary>
        [SugarColumn(Length = 500, IsNullable = true)]
        public string? Remark
        {
            get => _remark;
            set => SetProperty(ref _remark, value);
        }

        /// <summary>
        /// 当前值（运行时使用，不存储到数据库）
        /// </summary>
        [SugarColumn(IsIgnore = true)]
        public object? CurrentValue
        {
            get => _currentValue;
            set => SetProperty(ref _currentValue, value);
        }

        /// <summary>
        /// 最后一次读取错误信息（运行时使用，不存储到数据库）
        /// </summary>
        [SugarColumn(IsIgnore = true)]
        public string? LastError
        {
            get => _lastError;
            set
            {
                if (SetProperty(ref _lastError, value))
                {
                    OnPropertyChanged(nameof(HasError));
                }
            }
        }

        /// <summary>
        /// 是否读取失败
        /// </summary>
        [SugarColumn(IsIgnore = true)]
        public bool HasError => !string.IsNullOrEmpty(LastError);

        /// <summary>
        /// 导航属性：关联的PLC连接（不映射到数据库）
        /// </summary>
        [SugarColumn(IsIgnore = true)]
        public PlcConnection? PlcConnection { get; set; }
    }
}
