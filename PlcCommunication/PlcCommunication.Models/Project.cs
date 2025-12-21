using System.ComponentModel;
using System.Runtime.CompilerServices;
using SqlSugar;

namespace PlcCommunication.Models
{
    /// <summary>
    /// 项目数据库实体
    /// </summary>
    [SugarTable("Projects")]
    public class Project
    {
        /// <summary>
        /// 主键ID
        /// </summary>
        [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
        public int Id { get; set; }

        /// <summary>
        /// 项目名称（唯一）
        /// </summary>
        [SugarColumn(Length = 100, IsNullable = false)]
        public string ProjectName { get; set; } = string.Empty;

        /// <summary>
        /// 项目描述
        /// </summary>
        [SugarColumn(Length = 500, IsNullable = true)]
        public string? Description { get; set; }

        /// <summary>
        /// 是否启用数据转发
        /// </summary>
        public bool IsForwardEnabled { get; set; } = true;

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
        /// 转换为ProjectItem
        /// </summary>
        public ProjectItem ToItem()
        {
            return new ProjectItem
            {
                Id = this.Id,
                ProjectName = this.ProjectName,
                Description = this.Description ?? string.Empty,
                IsForwardEnabled = this.IsForwardEnabled
            };
        }
    }

    /// <summary>
    /// 项目项模型（用于UI显示，支持属性变更通知）
    /// </summary>
    public class ProjectItem : INotifyPropertyChanged
    {
        private int _id;
        private string _projectName = string.Empty;
        private string _description = string.Empty;
        private bool _isForwardEnabled = true;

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
        /// 数据库ID
        /// </summary>
        public int Id
        {
            get => _id;
            set => SetProperty(ref _id, value);
        }

        /// <summary>
        /// 项目名称
        /// </summary>
        public string ProjectName
        {
            get => _projectName;
            set => SetProperty(ref _projectName, value);
        }

        /// <summary>
        /// 项目描述
        /// </summary>
        public string Description
        {
            get => _description;
            set => SetProperty(ref _description, value);
        }

        /// <summary>
        /// 是否启用数据转发
        /// </summary>
        public bool IsForwardEnabled
        {
            get => _isForwardEnabled;
            set
            {
                if (SetProperty(ref _isForwardEnabled, value))
                {
                    OnPropertyChanged(nameof(ForwardStatusText));
                }
            }
        }

        /// <summary>
        /// 转发状态文本
        /// </summary>
        [SugarColumn(IsIgnore = true)]
        public string ForwardStatusText => IsForwardEnabled ? "转发中" : "已停止";

        /// <summary>
        /// 转换为Project实体
        /// </summary>
        public Project ToEntity()
        {
            return new Project
            {
                Id = this.Id,
                ProjectName = this.ProjectName,
                Description = this.Description,
                IsForwardEnabled = this.IsForwardEnabled
            };
        }
    }
}
