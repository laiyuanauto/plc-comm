using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using PlcCommunication.Models.Rbac;

namespace PlcCommunication.App.Services;

public class UserSession : INotifyPropertyChanged
{
    private static readonly Lazy<UserSession> _instance = new Lazy<UserSession>(() => new UserSession());

    private int _userId;
    private string _userName = string.Empty;
    private string _externalUserId = string.Empty;
    private string _roleName = string.Empty;
    private bool _isAuthenticated;

    public static UserSession Current => _instance.Value;

    public int UserId
    {
        get => _userId;
        private set
        {
            _userId = value;
            OnPropertyChanged();
        }
    }

    public string UserName
    {
        get => _userName;
        private set
        {
            _userName = value;
            OnPropertyChanged();
        }
    }

    public string ExternalUserId
    {
        get => _externalUserId;
        private set
        {
            _externalUserId = value;
            OnPropertyChanged();
        }
    }

    public string RoleName
    {
        get => _roleName;
        private set
        {
            _roleName = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsAdmin));
            OnPropertyChanged(nameof(CanConfigWrite));
            OnPropertyChanged(nameof(CanPlcWrite));
            OnPropertyChanged(nameof(IsVariableGridReadOnly));
            OnPropertyChanged(nameof(CurrentUserDisplay));
        }
    }

    public bool IsAuthenticated
    {
        get => _isAuthenticated;
        private set
        {
            _isAuthenticated = value;
            OnPropertyChanged();
        }
    }

    public bool IsAdmin => RoleName == "Administrator";

    public bool CanConfigWrite => IsAdmin;

    public bool CanPlcWrite
    {
        get
        {
            if (!IsAdmin)
            {
                return RoleName == "Operator";
            }
            return true;
        }
    }

    public bool IsVariableGridReadOnly => !CanPlcWrite;

    public string CurrentUserDisplay
    {
        get
        {
            if (!IsAuthenticated)
            {
                return string.Empty;
            }
            return UserName + " (" + RoleDisplayName + ")";
        }
    }

    private string RoleDisplayName => RoleName switch
    {
        "Administrator" => "管理员",
        "Operator" => "操作员",
        "Viewer" => "观察者",
        _ => RoleName,
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Login(RbacUser user, string roleName)
    {
        UserId = user.Id;
        UserName = user.UserName;
        ExternalUserId = user.ExternalUserId;
        RoleName = roleName;
        IsAuthenticated = true;
    }

    public void Logout()
    {
        UserId = 0;
        UserName = string.Empty;
        ExternalUserId = string.Empty;
        RoleName = string.Empty;
        IsAuthenticated = false;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
