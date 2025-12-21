using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace PlcDataReceiver.Models
{
    /// <summary>
    /// 变量数据模型
    /// </summary>
    public class VariableData : INotifyPropertyChanged
    {
        private string _name = string.Empty;
        private string _address = string.Empty;
        private string _dataType = string.Empty;
        private object? _value;
        private string _stationName = string.Empty;
        private string _projectName = string.Empty;
        private string _remark = string.Empty;

        public string Name
        {
            get => _name;
            set { _name = value; OnPropertyChanged(); }
        }

        public string Address
        {
            get => _address;
            set { _address = value; OnPropertyChanged(); }
        }

        public string DataType
        {
            get => _dataType;
            set { _dataType = value; OnPropertyChanged(); }
        }

        public object? Value
        {
            get => _value;
            set { _value = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayValue)); }
        }

        public string StationName
        {
            get => _stationName;
            set { _stationName = value; OnPropertyChanged(); }
        }

        public string ProjectName
        {
            get => _projectName;
            set { _projectName = value; OnPropertyChanged(); }
        }

        public string Remark
        {
            get => _remark;
            set { _remark = value; OnPropertyChanged(); }
        }

        /// <summary>
        /// 显示值（用于UI绑定）
        /// </summary>
        public string DisplayValue => Value?.ToString() ?? "N/A";

        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    /// <summary>
    /// 数据包模型
    /// </summary>
    public class DataPacket
    {
        public string Type { get; set; } = string.Empty;
        public DateTime Timestamp { get; set; }
        public List<VariableData> Variables { get; set; } = new();
        public string? Message { get; set; }
    }
}
