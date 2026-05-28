using System.Windows;
using System.Windows.Controls;
using MaterialDesignThemes.Wpf;
using PlcCommunication.Core;
using PlcCommunication.Models;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;

namespace PlcCommunication.App
{
    public partial class EditVariableDialog : Window
    {
        // PLC 变量编辑字段
        private TextBox? _txtName;
        private TextBox? _txtAddress;
        private ComboBox? _cmbType;
        private TextBox? _txtRemark;

        // WinCC 变量编辑字段
        private TextBox? _txtWinccName;
        private ComboBox? _cmbWinccDataType;
        private TextBox? _txtWinccRemark;

        private readonly bool _isWincc;

        public Variable? PlcVariable { get; private set; }
        public WinccVariable? WinccVariable { get; private set; }

        /// <summary>
        /// 编辑 PLC 变量
        /// </summary>
        public EditVariableDialog(Variable variable)
        {
            InitializeComponent();
            _isWincc = false;
            PlcVariable = variable;
            BuildPlcFields(variable);
        }

        /// <summary>
        /// 编辑 WinCC 变量
        /// </summary>
        public EditVariableDialog(WinccVariable variable)
        {
            InitializeComponent();
            _isWincc = true;
            WinccVariable = variable;
            BuildWinccFields(variable);
        }

        private void BuildPlcFields(Variable v)
        {
            _txtName = CreateTextBox("变量名", v.VariableName);
            _txtAddress = CreateTextBox("地址", v.VariableAddress);

            _cmbType = new ComboBox
            {
                ItemsSource = Enum.GetValues(typeof(PlcDataType)),
                SelectedItem = v.VariableType,
                Margin = new Thickness(0, 0, 0, 8)
            };
            HintAssist.SetHint(_cmbType, "数据类型");
            _cmbType.Style = (Style)FindResource("MaterialDesignFloatingHintComboBox");

            _txtRemark = CreateTextBox("备注", v.Remark ?? string.Empty);

            FieldsPanel.Children.Add(_txtName);
            FieldsPanel.Children.Add(_txtAddress);
            FieldsPanel.Children.Add(_cmbType);
            FieldsPanel.Children.Add(_txtRemark);
        }

        private void BuildWinccFields(WinccVariable v)
        {
            _txtWinccName = CreateTextBox("变量名", v.VariableName);

            _cmbWinccDataType = new ComboBox
            {
                ItemsSource = new[] { "Bit", "Byte", "Word", "DWord", "Int", "DInt", "Real", "String" },
                SelectedItem = v.DataType,
                Margin = new Thickness(0, 0, 0, 8)
            };
            HintAssist.SetHint(_cmbWinccDataType, "数据类型");
            _cmbWinccDataType.Style = (Style)FindResource("MaterialDesignFloatingHintComboBox");

            _txtWinccRemark = CreateTextBox("备注", v.Remark ?? string.Empty);

            FieldsPanel.Children.Add(_txtWinccName);
            FieldsPanel.Children.Add(_cmbWinccDataType);
            FieldsPanel.Children.Add(_txtWinccRemark);
        }

        private TextBox CreateTextBox(string hint, string value)
        {
            var textBox = new TextBox
            {
                Text = value,
                Margin = new Thickness(0, 0, 0, 8)
            };
            HintAssist.SetHint(textBox, hint);
            textBox.Style = (Style)FindResource("MaterialDesignFloatingHintTextBox");
            return textBox;
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            if (_isWincc)
            {
                if (string.IsNullOrWhiteSpace(_txtWinccName?.Text))
                {
                    MessageBox.Show("变量名不能为空", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                WinccVariable!.VariableName = _txtWinccName.Text.Trim();
                WinccVariable.DataType = _cmbWinccDataType?.SelectedItem?.ToString() ?? "Real";
                WinccVariable.Remark = string.IsNullOrWhiteSpace(_txtWinccRemark?.Text) ? null : _txtWinccRemark.Text.Trim();
            }
            else
            {
                if (string.IsNullOrWhiteSpace(_txtName?.Text) || string.IsNullOrWhiteSpace(_txtAddress?.Text))
                {
                    MessageBox.Show("变量名和地址不能为空", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                PlcVariable!.VariableName = _txtName.Text.Trim();
                PlcVariable.VariableAddress = _txtAddress.Text.Trim();
                PlcVariable.VariableType = (PlcDataType)(_cmbType?.SelectedItem ?? PlcDataType.Bit);
                PlcVariable.Remark = string.IsNullOrWhiteSpace(_txtRemark?.Text) ? null : _txtRemark.Text.Trim();
            }

            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
