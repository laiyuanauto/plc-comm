using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PlcCommunication.App.Services;
using PlcCommunication.Models;
using PlcCommunication.Models.Rbac;

namespace PlcCommunication.App;

public partial class LoginWindow : Window
{
    public bool LoginSucceeded { get; private set; }

    public LoginWindow()
    {
        InitializeComponent();
        UsernameBox.Focus();
    }

    private void LoginButton_Click(object sender, RoutedEventArgs e)
    {
        DoLogin();
    }

    private void InputBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Return)
        {
            DoLogin();
        }
    }

    private void DoLogin()
    {
        ErrorText.Visibility = Visibility.Collapsed;
        string? text = UsernameBox.Text?.Trim();
        string? text2 = ApiKeyBox.Password?.Trim();
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(text2))
        {
            ShowError("请输入用户名和密钥");
            return;
        }
        DbContext instance = DbContext.Instance;
        RbacApiKey? rbacApiKey = instance.ValidateApiKey(text2);
        if (rbacApiKey == null)
        {
            ShowError("密钥无效或已过期");
            return;
        }
        RbacUser? rbacUser = instance.GetRbacUserByExternalId(text);
        if (rbacUser == null || !rbacUser.IsActive)
        {
            ShowError("用户不存在或已禁用");
            return;
        }
        if (rbacApiKey.UserId.HasValue && rbacApiKey.UserId.Value != rbacUser.Id)
        {
            ShowError("密钥与用户不匹配");
            return;
        }
        List<RbacRole> userRoles = instance.GetUserRoles(rbacUser.Id);
        if (userRoles.Count == 0)
        {
            ShowError("用户未分配角色，请联系管理员");
            return;
        }
        string roleName = userRoles.Any(r => r.RoleName == "Administrator")
            ? "Administrator"
            : (userRoles.Any(r => r.RoleName == "Operator") ? "Operator" : "Viewer");
        UserSession.Current.Login(rbacUser, roleName);
        try
        {
            instance.AddOperationLog(new RbacOperationLog
            {
                UserId = rbacUser.Id,
                UserName = rbacUser.UserName,
                OperationType = "user:login",
                ResourceType = "system",
                Description = "用户登录成功，角色: " + roleName,
                IsSuccess = true
            });
        }
        catch
        {
        }
        LoginSucceeded = true;
        DialogResult = true;
        Close();
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
