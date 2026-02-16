using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using Microsoft.Win32;
using OfficeOpenXml;

namespace WinccConfigTool;

public class TagItem : INotifyPropertyChanged
{
    private bool _isSelected = true;
    private string _name = string.Empty;
    private string _dataType = "Real";
    private string? _remark;

    public bool IsSelected
    {
        get => _isSelected;
        set { _isSelected = value; OnPropertyChanged(); }
    }

    public string Name
    {
        get => _name;
        set { _name = value; OnPropertyChanged(); }
    }

    public string DataType
    {
        get => _dataType;
        set { _dataType = value; OnPropertyChanged(); }
    }

    public string? Remark
    {
        get => _remark;
        set { _remark = value; OnPropertyChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public partial class MainWindow : Window
{
    private readonly ObservableCollection<TagItem> _tags = new();

    public MainWindow()
    {
        InitializeComponent();
        DgVariables.ItemsSource = _tags;
    }

    private void BtnImport_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Excel 文件|*.xlsx",
            Title = "选择 WinCC 变量 Excel 文件"
        };

        if (dialog.ShowDialog() != true) return;

        try
        {
            _tags.Clear();
            using var package = new ExcelPackage(new FileInfo(dialog.FileName));
            var ws = package.Workbook.Worksheets[0];
            int rows = ws.Dimension?.Rows ?? 0;

            for (int row = 2; row <= rows; row++)
            {
                var name = ws.Cells[row, 1].Text?.Trim();
                if (string.IsNullOrWhiteSpace(name)) continue;

                var dataType = ws.Cells[row, 2].Text?.Trim();
                var remark = ws.Cells[row, 3].Text?.Trim();

                _tags.Add(new TagItem
                {
                    Name = name,
                    DataType = string.IsNullOrWhiteSpace(dataType) ? "Real" : dataType,
                    Remark = string.IsNullOrWhiteSpace(remark) ? null : remark
                });
            }

            TxtFileName.Text = $"{System.IO.Path.GetFileName(dialog.FileName)}（共 {_tags.Count} 个变量）";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导入失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnSelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var t in _tags) t.IsSelected = true;
    }

    private void BtnDeselectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var t in _tags) t.IsSelected = false;
    }

    private void BtnGenerate_Click(object sender, RoutedEventArgs e)
    {
        var selected = _tags.Where(t => t.IsSelected).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show("请至少勾选一个变量", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var config = new
        {
            WinccForwarder = new
            {
                TcpPort = 8890,
                CollectionIntervalMs = 3000,
                Tags = selected.Select(t => new
                {
                    t.Name,
                    t.DataType,
                    Remark = t.Remark ?? string.Empty
                }).ToArray()
            }
        };

        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never
        };

        TxtJson.Text = JsonSerializer.Serialize(config, options);
        TxtCount.Text = $"已选中 {selected.Count} 个变量";
    }

    private void BtnCopy_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TxtJson.Text))
        {
            MessageBox.Show("请先生成 JSON", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Clipboard.SetText(TxtJson.Text);
        MessageBox.Show("已复制到剪贴板", "成功", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TxtJson.Text))
        {
            MessageBox.Show("请先生成 JSON", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Filter = "JSON 文件|*.json",
            FileName = "appsettings.json",
            Title = "保存配置文件"
        };

        if (dialog.ShowDialog() != true) return;

        try
        {
            File.WriteAllText(dialog.FileName, TxtJson.Text);
            MessageBox.Show($"已保存到: {dialog.FileName}", "成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"保存失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
