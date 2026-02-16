using System.ComponentModel;
using System.Runtime.CompilerServices;
using SqlSugar;

namespace PlcCommunication.Models
{
    /// <summary>
    /// WinCC 变量实体（数据库存储）
    /// </summary>
    [SugarTable("WinccVariables")]
    public class WinccVariable : INotifyPropertyChanged
    {
        private int _id;
        private string _variableName = string.Empty;
        private string _dataType = "Real";
        private int _deviceConfigId;
        private string? _remark;
        private object? _currentValue;
        private string? _writeValue;
        private string? _lastError;

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(name);
            return true;
        }

        [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
        public int Id
        {
            get => _id;
            set => SetProperty(ref _id, value);
        }

        /// <summary>
        /// WinCC 变量名（必须与 WinCC 中的变量名完全一致）
        /// </summary>
        [SugarColumn(Length = 200, IsNullable = false)]
        public string VariableName
        {
            get => _variableName;
            set => SetProperty(ref _variableName, value);
        }

        /// <summary>
        /// 数据类型（Bit, Byte, Word, DWord, Int, DInt, Real, String）
        /// </summary>
        [SugarColumn(Length = 50, IsNullable = false)]
        public string DataType
        {
            get => _dataType;
            set => SetProperty(ref _dataType, value);
        }

        /// <summary>
        /// 所属设备配置ID
        /// </summary>
        public int DeviceConfigId
        {
            get => _deviceConfigId;
            set => SetProperty(ref _deviceConfigId, value);
        }

        /// <summary>
        /// 备注
        /// </summary>
        [SugarColumn(Length = 500, IsNullable = true)]
        public string? Remark
        {
            get => _remark;
            set => SetProperty(ref _remark, value);
        }

        public DateTime CreateTime { get; set; } = DateTime.Now;

        [SugarColumn(IsNullable = true)]
        public DateTime? UpdateTime { get; set; }

        /// <summary>
        /// 当前值（运行时，不存储）
        /// </summary>
        [SugarColumn(IsIgnore = true)]
        public object? CurrentValue
        {
            get => _currentValue;
            set => SetProperty(ref _currentValue, value);
        }

        /// <summary>
        /// 用户输入的待写入值（运行时，不存储）
        /// </summary>
        [SugarColumn(IsIgnore = true)]
        public string? WriteValue
        {
            get => _writeValue;
            set => SetProperty(ref _writeValue, value);
        }

        /// <summary>
        /// 最后错误信息（运行时，不存储）
        /// </summary>
        [SugarColumn(IsIgnore = true)]
        public string? LastError
        {
            get => _lastError;
            set
            {
                if (SetProperty(ref _lastError, value))
                    OnPropertyChanged(nameof(HasError));
            }
        }

        [SugarColumn(IsIgnore = true)]
        public bool HasError => !string.IsNullOrEmpty(LastError);
    }
}
