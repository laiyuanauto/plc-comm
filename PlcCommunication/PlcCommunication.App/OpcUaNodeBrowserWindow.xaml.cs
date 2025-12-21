using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Opc.Ua;
using PlcCommunication.Core;

namespace PlcCommunication.App;

/// <summary>
/// OPC UA 节点浏览器窗口
/// </summary>
public partial class OpcUaNodeBrowserWindow : Window, INotifyPropertyChanged
{
    private readonly OpcUaClient _client;
    private readonly Stack<string?> _navigationHistory = new();
    private readonly Stack<string> _pathHistory = new();  // 路径名称历史
    private string? _currentNodeId;
    private string _currentPath = "";  // 当前路径（如 "数据块1.Data"）
    private bool _isLoading;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// 节点列表
    /// </summary>
    public ObservableCollection<OpcUaNodeItem> Nodes { get; } = new();

    /// <summary>
    /// 已选变量列表
    /// </summary>
    public ObservableCollection<SelectedVariableItem> SelectedVariables { get; } = new();

    /// <summary>
    /// 是否有选中的变量
    /// </summary>
    public bool HasSelectedVariables => SelectedVariables.Count > 0;

    /// <summary>
    /// 导入的变量结果
    /// </summary>
    public List<SelectedVariableItem>? ImportedVariables { get; private set; }

    public OpcUaNodeBrowserWindow(OpcUaClient client)
    {
        InitializeComponent();
        DataContext = this;
        _client = client ?? throw new ArgumentNullException(nameof(client));

        NodeListView.ItemsSource = Nodes;
        SelectedVariablesListView.ItemsSource = SelectedVariables;

        SelectedVariables.CollectionChanged += (s, e) => OnPropertyChanged(nameof(HasSelectedVariables));

        Loaded += async (s, e) => await BrowseNodesAsync(null);
    }

    /// <summary>
    /// 浏览节点
    /// </summary>
    private async Task BrowseNodesAsync(string? nodeId)
    {
        if (_isLoading) return;
        _isLoading = true;

        try
        {
            Nodes.Clear();
            _currentNodeId = nodeId;
            CurrentPathText.Text = string.IsNullOrEmpty(_currentPath) ? "/" : _currentPath;

            var references = await _client.BrowseNodesAsync(nodeId);

            foreach (var reference in references)
            {
                // 跳过空节点
                if (reference == null) continue;

                var displayName = reference.DisplayName?.Text;
                // 跳过没有显示名称的节点
                if (string.IsNullOrWhiteSpace(displayName)) continue;

                var nodeIdStr = reference.NodeId.ToString();
                Nodes.Add(new OpcUaNodeItem
                {
                    DisplayName = displayName,
                    NodeId = nodeIdStr,
                    NodeClass = reference.NodeClass,
                    BrowseName = reference.BrowseName.Name,
                    TypeDefinition = reference.TypeDefinition?.ToString()
                });
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"浏览节点失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isLoading = false;
        }
    }

    /// <summary>
    /// 刷新按钮点击
    /// </summary>
    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await BrowseNodesAsync(_currentNodeId);
    }

    /// <summary>
    /// 返回上级按钮点击
    /// </summary>
    private async void GoUpButton_Click(object sender, RoutedEventArgs e)
    {
        if (_navigationHistory.Count > 0)
        {
            var parentNodeId = _navigationHistory.Pop();

            // 同时恢复路径
            if (_pathHistory.Count > 0)
            {
                _pathHistory.Pop();
                _currentPath = string.Join(".", _pathHistory.Reverse());
            }

            await BrowseNodesAsync(parentNodeId);
        }
        else if (_currentNodeId != null)
        {
            _currentPath = "";
            _pathHistory.Clear();
            await BrowseNodesAsync(null);
        }
    }

    /// <summary>
    /// 节点列表选择变化
    /// </summary>
    private async void NodeListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NodeListView.SelectedItem is OpcUaNodeItem selectedNode)
        {
            await ShowNodeDetailsAsync(selectedNode);
        }
        else
        {
            ClearNodeDetails();
        }
    }

    /// <summary>
    /// 节点列表双击（进入子节点或添加变量）
    /// </summary>
    private async void NodeListView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (NodeListView.SelectedItem is OpcUaNodeItem selectedNode)
        {
            if (selectedNode.NodeClass == NodeClass.Variable)
            {
                // 变量节点：先检查是否有子节点（如数组元素）
                try
                {
                    var childNodes = await _client.BrowseNodesAsync(selectedNode.NodeId);
                    if (childNodes.Count > 0)
                    {
                        // 有子节点，进入浏览（如数组变量）
                        _navigationHistory.Push(_currentNodeId);
                        _pathHistory.Push(selectedNode.DisplayName);
                        _currentPath = string.Join(".", _pathHistory.Reverse());
                        await BrowseNodesAsync(selectedNode.NodeId);
                    }
                    else
                    {
                        // 没有子节点，添加到选中列表
                        AddVariableToSelection(selectedNode);
                    }
                }
                catch
                {
                    // 浏览失败，尝试添加到选中列表
                    AddVariableToSelection(selectedNode);
                }
            }
            else
            {
                // 其他类型节点（Object, ObjectType, DataType, View 等）：进入浏览子节点
                _navigationHistory.Push(_currentNodeId);
                _pathHistory.Push(selectedNode.DisplayName);
                _currentPath = string.Join(".", _pathHistory.Reverse());
                await BrowseNodesAsync(selectedNode.NodeId);
            }
        }
    }

    /// <summary>
    /// 显示节点详情
    /// </summary>
    private async Task ShowNodeDetailsAsync(OpcUaNodeItem node)
    {
        DetailDisplayName.Text = node.DisplayName;
        DetailNodeId.Text = node.NodeId;
        DetailNodeClass.Text = node.NodeClassDisplay;
        DetailDataType.Text = "";
        DetailValue.Text = "";
        DetailDescription.Text = "";

        // 如果是变量节点，读取更多信息
        if (node.NodeClass == NodeClass.Variable)
        {
            try
            {
                var nodeInfo = await _client.GetNodeInfoAsync(node.NodeId);
                if (nodeInfo != null)
                {
                    DetailDataType.Text = nodeInfo.DataType;
                    DetailValue.Text = nodeInfo.Value?.ToString() ?? "(null)";
                    DetailDescription.Text = nodeInfo.Description;
                }
            }
            catch (Exception ex)
            {
                DetailValue.Text = $"读取失败: {ex.Message}";
            }
        }
    }

    /// <summary>
    /// 清空节点详情
    /// </summary>
    private void ClearNodeDetails()
    {
        DetailDisplayName.Text = "";
        DetailNodeId.Text = "";
        DetailNodeClass.Text = "";
        DetailDataType.Text = "";
        DetailValue.Text = "";
        DetailDescription.Text = "";
    }

    /// <summary>
    /// 添加选中按钮点击（支持多选）
    /// </summary>
    private async void AddSelectedButton_Click(object sender, RoutedEventArgs e)
    {
        var selectedNodes = NodeListView.SelectedItems.Cast<OpcUaNodeItem>().ToList();

        if (selectedNodes.Count == 0)
            return;

        int addedCount = 0;
        int skippedDuplicate = 0;
        int skippedNonVariable = 0;

        foreach (var node in selectedNodes)
        {
            // 检查是否已添加
            if (SelectedVariables.Any(v => v.NodeId == node.NodeId))
            {
                skippedDuplicate++;
                continue;
            }

            // 只添加变量节点
            if (node.NodeClass != NodeClass.Variable)
            {
                skippedNonVariable++;
                continue;
            }

            // 从 NodeId 中提取变量名
            string variableName = ExtractVariableNameFromNodeId(node.NodeId);

            // 获取数据类型
            string dataType = "Real"; // 默认
            try
            {
                var nodeInfo = await _client.GetNodeInfoAsync(node.NodeId);
                if (nodeInfo != null)
                {
                    dataType = MapOpcUaDataType(nodeInfo.DataType);
                }
            }
            catch
            {
                // 使用默认类型
            }

            SelectedVariables.Add(new SelectedVariableItem
            {
                VariableName = variableName,
                NodeId = node.NodeId,
                DataType = dataType
            });

            addedCount++;
        }

        // 如果有跳过的项，显示提示
        if (skippedDuplicate > 0 || skippedNonVariable > 0)
        {
            var messages = new List<string>();
            if (addedCount > 0)
                messages.Add($"已添加 {addedCount} 个变量");
            if (skippedDuplicate > 0)
                messages.Add($"跳过 {skippedDuplicate} 个重复变量");
            if (skippedNonVariable > 0)
                messages.Add($"跳过 {skippedNonVariable} 个非变量节点");

            MessageBox.Show(string.Join("\n", messages), "添加结果", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    /// <summary>
    /// 添加变量到选中列表
    /// </summary>
    private async void AddVariableToSelection(OpcUaNodeItem node)
    {
        // 检查是否已添加
        if (SelectedVariables.Any(v => v.NodeId == node.NodeId))
        {
            MessageBox.Show("该变量已在列表中", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // 只添加变量节点
        if (node.NodeClass != NodeClass.Variable)
        {
            MessageBox.Show("只能添加变量节点", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // 从 NodeId 中提取变量名
        // 格式: ns=3;s="数据块_1"."Data"[0] -> "数据块_1"."Data"[0]
        string variableName = ExtractVariableNameFromNodeId(node.NodeId);

        // 获取数据类型
        string dataType = "Real"; // 默认
        try
        {
            var nodeInfo = await _client.GetNodeInfoAsync(node.NodeId);
            if (nodeInfo != null)
            {
                dataType = MapOpcUaDataType(nodeInfo.DataType);
            }
        }
        catch
        {
            // 使用默认类型
        }

        SelectedVariables.Add(new SelectedVariableItem
        {
            VariableName = variableName,
            NodeId = node.NodeId,
            DataType = dataType
        });
    }

    /// <summary>
    /// 从 NodeId 中提取变量名
    /// </summary>
    /// <param name="nodeId">NodeId 字符串，如 ns=3;s="数据块_1"."Data"[0]</param>
    /// <returns>变量名，如 数据块_1.Data[0]</returns>
    private string ExtractVariableNameFromNodeId(string nodeId)
    {
        if (string.IsNullOrEmpty(nodeId))
            return nodeId;

        string result = nodeId;

        // 查找分号后的 s= 部分
        // 格式: ns=3;s="数据块_1"."Data"[0]
        int semicolonIndex = nodeId.IndexOf(';');
        if (semicolonIndex >= 0)
        {
            string afterSemicolon = nodeId.Substring(semicolonIndex + 1);

            // 检查是否以 s= 开头
            if (afterSemicolon.StartsWith("s=", StringComparison.OrdinalIgnoreCase))
            {
                result = afterSemicolon.Substring(2);
            }
            // 检查是否以 i= 开头
            else if (afterSemicolon.StartsWith("i=", StringComparison.OrdinalIgnoreCase))
            {
                result = afterSemicolon.Substring(2);
            }
            // 检查是否以 g= 开头 (GUID)
            else if (afterSemicolon.StartsWith("g=", StringComparison.OrdinalIgnoreCase))
            {
                result = afterSemicolon.Substring(2);
            }
            // 检查是否以 b= 开头 (ByteString)
            else if (afterSemicolon.StartsWith("b=", StringComparison.OrdinalIgnoreCase))
            {
                result = afterSemicolon.Substring(2);
            }
        }

        // 去掉双引号
        result = result.Replace("\"", "");

        return result;
    }

    /// <summary>
    /// 映射 OPC UA 数据类型到 PLC 数据类型
    /// </summary>
    private string MapOpcUaDataType(string opcUaDataType)
    {
        // OPC UA 数据类型通常是 NodeId 格式，如 "i=6" (Int32)
        // 或者是类型名称
        var typeName = opcUaDataType.ToLower();

        if (typeName.Contains("boolean") || typeName.Contains("bool") || typeName == "i=1")
            return "Bit";
        if (typeName.Contains("sbyte") || typeName == "i=2")
            return "Byte";
        if (typeName.Contains("byte") || typeName == "i=3")
            return "Byte";
        if (typeName.Contains("int16") || typeName == "i=4")
            return "Int";
        if (typeName.Contains("uint16") || typeName == "i=5")
            return "Word";
        if (typeName.Contains("int32") || typeName == "i=6")
            return "DInt";
        if (typeName.Contains("uint32") || typeName == "i=7")
            return "DWord";
        if (typeName.Contains("float") || typeName == "i=10")
            return "Real";
        if (typeName.Contains("double") || typeName == "i=11")
            return "Real";
        if (typeName.Contains("string") || typeName == "i=12")
            return "String";

        return "Real"; // 默认
    }

    /// <summary>
    /// 移除选中按钮点击
    /// </summary>
    private void RemoveSelectedButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedVariablesListView.SelectedItem is SelectedVariableItem selectedVar)
        {
            SelectedVariables.Remove(selectedVar);
        }
    }

    /// <summary>
    /// 清空列表按钮点击
    /// </summary>
    private void ClearSelectedButton_Click(object sender, RoutedEventArgs e)
    {
        SelectedVariables.Clear();
    }

    /// <summary>
    /// 导入按钮点击
    /// </summary>
    private void ImportButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedVariables.Count == 0)
        {
            MessageBox.Show("请先选择要导入的变���", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        ImportedVariables = SelectedVariables.ToList();
        DialogResult = true;
        Close();
    }

    /// <summary>
    /// 关闭按钮点击
    /// </summary>
    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

/// <summary>
/// OPC UA 节点项
/// </summary>
public class OpcUaNodeItem
{
    public string DisplayName { get; set; } = string.Empty;
    public string NodeId { get; set; } = string.Empty;
    public NodeClass NodeClass { get; set; }
    public string BrowseName { get; set; } = string.Empty;
    public string? TypeDefinition { get; set; }

    public string NodeClassDisplay => NodeClass switch
    {
        NodeClass.Object => "对象",
        NodeClass.Variable => "变量",
        NodeClass.Method => "方法",
        NodeClass.ObjectType => "对象类型",
        NodeClass.VariableType => "变量类型",
        NodeClass.ReferenceType => "引用类型",
        NodeClass.DataType => "数据类型",
        NodeClass.View => "视图",
        _ => NodeClass.ToString()
    };
}

/// <summary>
/// 已选变量项
/// </summary>
public class SelectedVariableItem
{
    public string VariableName { get; set; } = string.Empty;
    public string NodeId { get; set; } = string.Empty;
    public string DataType { get; set; } = "Real";
}
