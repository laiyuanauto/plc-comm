using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using PlcCommunication.App.ViewModels;

namespace PlcCommunication.App;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        // 清理ViewModel资源
        if (DataContext is MainViewModel viewModel)
        {
            viewModel.Cleanup();
        }
    }
}

