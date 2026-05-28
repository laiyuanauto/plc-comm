using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Web;
using PlcCommunication.Core;

namespace PlcCommunication.Models.Rbac;

public class RbacRequestHandler : IRbacRequestHandler
{
    private class CheckPermissionRequest
    {
        public string ExternalUserId { get; set; } = string.Empty;
        public string PermissionCode { get; set; } = string.Empty;
        public string? ResourceType { get; set; }
        public string? ResourceId { get; set; }
    }

    private class SetPermissionsRequest
    {
        public List<int> PermissionIds { get; set; } = new List<int>();
    }

    private class AssignRolesRequest
    {
        public List<int> RoleIds { get; set; } = new List<int>();
    }

    private class MqttAuthRequest
    {
        public string Username { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public string? Clientid { get; set; }
        public string? Peerhost { get; set; }
    }

    private class MqttAclRequest
    {
        public string Username { get; set; } = string.Empty;
        public string Topic { get; set; } = string.Empty;
        public string Action { get; set; } = string.Empty;
        public int? Qos { get; set; }
    }

    private readonly DbContext _db = DbContext.Instance;

    private readonly JsonSerializerOptions _jsonOptions = new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public bool ValidateApiKey(string? apiKey)
    {
        if (string.IsNullOrEmpty(apiKey))
        {
            return false;
        }
        return _db.ValidateApiKey(apiKey) != null;
    }

    public async Task<RbacApiResponse> HandleRequestAsync(string method, string path, string? body, string? apiKey, string? clientIp)
    {
        return await Task.Run(() =>
        {
            try
            {
                int queryIndex = path.IndexOf('?');
                string pathOnly = queryIndex >= 0 ? path.Substring(0, queryIndex) : path;
                string queryString = queryIndex >= 0 ? path.Substring(queryIndex + 1) : "";
                string[] segments = pathOnly.Trim('/').Split('/');
                if (segments.Length < 2)
                {
                    return RbacApiResponse.NotFound("未知的 API 路径");
                }
                string resource = segments[1];
                if (method != "GET" && IsManagementResource(resource) && !HasManagePermission(apiKey))
                {
                    return RbacApiResponse.Forbidden("需要 user:manage 权限才能执行此操作");
                }
                var caller = ResolveCallerInfo(apiKey);

                return resource switch
                {
                    "auth" => HandleAuth(method, segments, body, clientIp),
                    "roles" => HandleRoles(method, segments, body, caller, clientIp),
                    "users" => HandleUsers(method, segments, body, caller, clientIp),
                    "permissions" => HandlePermissions(method),
                    "authorizations" => HandleAuthorizations(method, segments, body, caller, clientIp),
                    "keys" => HandleKeys(method, segments, body, caller, clientIp),
                    "logs" => HandleLogs(method, queryString),
                    "writeLogs" => HandleWriteLogs(method, queryString),
                    "mqtt" => HandleMqtt(method, segments, body, clientIp),
                    _ => RbacApiResponse.NotFound("未知的资源: " + resource)
                };
            }
            catch (Exception ex)
            {
                return RbacApiResponse.Error("请求处理异常: " + ex.Message);
            }
        });
    }

    private (int UserId, string UserName) ResolveCallerInfo(string? apiKey)
    {
        if (string.IsNullOrEmpty(apiKey))
        {
            return (UserId: 0, UserName: "LocalAdmin");
        }
        RbacApiKey? rbacApiKey = _db.ValidateApiKey(apiKey);
        if (rbacApiKey == null)
        {
            return (UserId: 0, UserName: "Unknown");
        }
        if (!rbacApiKey.UserId.HasValue)
        {
            return (UserId: 0, UserName: "ApiKey:" + rbacApiKey.KeyName);
        }
        RbacUser? rbacUserById = _db.GetRbacUserById(rbacApiKey.UserId.Value);
        if (rbacUserById == null)
        {
            return (UserId: 0, UserName: "ApiKey:" + rbacApiKey.KeyName);
        }
        return (UserId: rbacUserById.Id, UserName: rbacUserById.UserName);
    }

    private void LogOperation((int UserId, string UserName) caller, string operationType, string resourceType, string? resourceId, string description, bool isSuccess, string? failReason = null, string? clientIp = null)
    {
        try
        {
            _db.AddOperationLog(new RbacOperationLog
            {
                UserId = caller.UserId,
                UserName = caller.UserName,
                OperationType = operationType,
                ResourceType = resourceType,
                ResourceId = resourceId,
                Description = description,
                IsSuccess = isSuccess,
                FailReason = failReason,
                ClientIp = clientIp
            });
        }
        catch (Exception)
        {
        }
    }

    private RbacApiResponse HandleAuth(string method, string[] segments, string? body, string? clientIp)
    {
        if (method != "POST" || segments.Length < 3 || segments[2] != "check-permission")
        {
            return RbacApiResponse.NotFound("未知的认证接口");
        }
        if (string.IsNullOrEmpty(body))
        {
            return RbacApiResponse.BadRequest("请求体不能为空");
        }
        CheckPermissionRequest? req = JsonSerializer.Deserialize<CheckPermissionRequest>(body, _jsonOptions);
        if (req == null || string.IsNullOrEmpty(req.ExternalUserId) || string.IsNullOrEmpty(req.PermissionCode))
        {
            return RbacApiResponse.BadRequest("externalUserId 和 permissionCode 不能为空");
        }
        var (allowed, user, roles) = _db.CheckPermissionDetail(req.ExternalUserId, req.PermissionCode, req.ResourceType, req.ResourceId);
        if (user != null)
        {
            _db.AddOperationLog(new RbacOperationLog
            {
                UserId = user.Id,
                UserName = user.UserName,
                OperationType = req.PermissionCode,
                ResourceType = req.ResourceType ?? "",
                ResourceId = req.ResourceId,
                Description = "权限验证: " + req.PermissionCode,
                IsSuccess = allowed,
                FailReason = allowed ? null : ("用户没有 " + req.PermissionCode + " 权限"),
                ClientIp = clientIp
            });
        }
        return RbacApiResponse.Ok(new
        {
            success = true,
            allowed = allowed,
            userId = user?.Id,
            userName = user?.UserName,
            roles = roles,
            message = allowed ? "权限验证通过" : (user == null ? "用户不存在或已禁用" : ("用户没有 " + req.PermissionCode + " 权限"))
        });
    }

    private RbacApiResponse HandleRoles(string method, string[] segments, string? body, (int UserId, string UserName) caller, string? clientIp)
    {
        switch (method)
        {
            case "GET":
            {
                var data = _db.GetAllRbacRoles().Select(r => new
                {
                    Id = r.Id,
                    RoleName = r.RoleName,
                    Description = r.Description,
                    permissions = _db.GetRolePermissions(r.Id).Select(p => new { p.Id, p.PermissionCode, p.PermissionName }).ToList()
                }).ToList();
                return RbacApiResponse.Ok(new { success = true, data });
            }
            case "POST":
            {
                if (string.IsNullOrEmpty(body))
                    return RbacApiResponse.BadRequest("请求体不能为空");
                RbacRole? role = JsonSerializer.Deserialize<RbacRole>(body, _jsonOptions);
                if (role == null || string.IsNullOrEmpty(role.RoleName))
                    return RbacApiResponse.BadRequest("roleName 不能为空");
                role.Id = _db.AddRbacRole(role);
                LogOperation(caller, "create", "role", role.Id.ToString(), "创建角色: " + role.RoleName, isSuccess: true, null, clientIp);
                return RbacApiResponse.Created(new { success = true, data = new { role.Id, role.RoleName, role.Description } });
            }
            case "PUT":
            {
                if (segments.Length >= 4 && segments[3] == "permissions" && int.TryParse(segments[2], out var roleId))
                {
                    if (string.IsNullOrEmpty(body))
                        return RbacApiResponse.BadRequest("请求体不能为空");
                    SetPermissionsRequest? req = JsonSerializer.Deserialize<SetPermissionsRequest>(body, _jsonOptions);
                    if (req?.PermissionIds == null)
                        return RbacApiResponse.BadRequest("permissionIds 不能为空");
                    _db.SetRolePermissions(roleId, req.PermissionIds);
                    LogOperation(caller, "update", "role", roleId.ToString(), "更新角色权限, permissionIds: [" + string.Join(",", req.PermissionIds) + "]", isSuccess: true, null, clientIp);
                    return RbacApiResponse.Ok(new { success = true, message = "角色权限已更新" });
                }
                return RbacApiResponse.NotFound("未知的角色操作");
            }
            default:
                return RbacApiResponse.BadRequest("不支持的方法: " + method);
        }
    }

    private RbacApiResponse HandlePermissions(string method)
    {
        if (method != "GET")
            return RbacApiResponse.BadRequest("不支持的方法: " + method);
        var permissions = _db.GetAllRbacPermissions();
        return RbacApiResponse.Ok(new
        {
            success = true,
            data = permissions.Select(p => new { p.Id, p.PermissionCode, p.PermissionName, p.ResourceType }).ToList()
        });
    }

    private RbacApiResponse HandleUsers(string method, string[] segments, string? body, (int UserId, string UserName) caller, string? clientIp)
    {
        if (method == "GET")
        {
            var data = _db.GetAllRbacUsers().Select(u => new
            {
                Id = u.Id,
                ExternalUserId = u.ExternalUserId,
                UserName = u.UserName,
                IsActive = u.IsActive,
                roles = _db.GetUserRoles(u.Id).Select(r => new { r.Id, r.RoleName }).ToList()
            }).ToList();
            return RbacApiResponse.Ok(new { success = true, data });
        }
        if (method == "POST")
        {
            if (segments.Length >= 4 && segments[3] == "roles" && int.TryParse(segments[2], out var userId))
            {
                if (string.IsNullOrEmpty(body))
                    return RbacApiResponse.BadRequest("请求体不能为空");
                AssignRolesRequest? req = JsonSerializer.Deserialize<AssignRolesRequest>(body, _jsonOptions);
                if (req?.RoleIds == null)
                    return RbacApiResponse.BadRequest("roleIds 不能为空");
                _db.AssignUserRoles(userId, req.RoleIds);
                LogOperation(caller, "update", "user", userId.ToString(), "分配用户角色, roleIds: [" + string.Join(",", req.RoleIds) + "]", isSuccess: true, null, clientIp);
                return RbacApiResponse.Ok(new { success = true, message = "用户角色已更新" });
            }
            if (string.IsNullOrEmpty(body))
                return RbacApiResponse.BadRequest("请求体不能为空");
            RbacUser? user = JsonSerializer.Deserialize<RbacUser>(body, _jsonOptions);
            if (user == null || string.IsNullOrEmpty(user.ExternalUserId))
                return RbacApiResponse.BadRequest("externalUserId 不能为空");
            int id = _db.AddOrUpdateRbacUser(user);
            RbacUser? savedUser = _db.GetRbacUserById(id);
            LogOperation(caller, "create", "user", id.ToString(), $"创建/更新用户: {user.ExternalUserId} ({user.UserName})", isSuccess: true, null, clientIp);
            return RbacApiResponse.Ok(new
            {
                success = true,
                data = new
                {
                    Id = savedUser?.Id,
                    ExternalUserId = savedUser?.ExternalUserId,
                    UserName = savedUser?.UserName,
                    IsActive = savedUser?.IsActive
                }
            });
        }
        return RbacApiResponse.BadRequest("不支持的方法: " + method);
    }

    private RbacApiResponse HandleAuthorizations(string method, string[] segments, string? body, (int UserId, string UserName) caller, string? clientIp)
    {
        switch (method)
        {
            case "GET":
            {
                if (segments.Length >= 3 && int.TryParse(segments[2], out var roleId))
                {
                    var auths = _db.GetRoleAuthorizations(roleId);
                    return RbacApiResponse.Ok(new
                    {
                        success = true,
                        data = auths.Select(a => new { a.Id, a.RoleId, a.ResourceType, a.ResourceId }).ToList()
                    });
                }
                return RbacApiResponse.BadRequest("请提供 roleId");
            }
            case "POST":
            {
                if (string.IsNullOrEmpty(body))
                    return RbacApiResponse.BadRequest("请求体不能为空");
                RbacResourceAuthorization? auth = JsonSerializer.Deserialize<RbacResourceAuthorization>(body, _jsonOptions);
                if (auth == null || auth.RoleId == 0 || string.IsNullOrEmpty(auth.ResourceType))
                    return RbacApiResponse.BadRequest("roleId 和 resourceType 不能为空");
                auth.Id = _db.AddResourceAuthorization(auth);
                LogOperation(caller, "create", "authorization", auth.Id.ToString(), $"添加资源授权: roleId={auth.RoleId}, resourceType={auth.ResourceType}, resourceId={auth.ResourceId}", isSuccess: true, null, clientIp);
                return RbacApiResponse.Created(new { success = true, data = new { auth.Id } });
            }
            case "DELETE":
            {
                if (segments.Length >= 3 && int.TryParse(segments[2], out var authId))
                {
                    if (_db.RemoveResourceAuthorization(authId))
                    {
                        LogOperation(caller, "delete", "authorization", authId.ToString(), $"删除资源授权: id={authId}", isSuccess: true, null, clientIp);
                        return RbacApiResponse.Ok(new { success = true, message = "授权已删除" });
                    }
                    return RbacApiResponse.NotFound("授权记录不存在");
                }
                return RbacApiResponse.BadRequest("请提供授权ID");
            }
            default:
                return RbacApiResponse.BadRequest("不支持的方法: " + method);
        }
    }

    private RbacApiResponse HandleLogs(string method, string queryString)
    {
        if (method != "GET")
            return RbacApiResponse.BadRequest("不支持的方法: " + method);
        NameValueCollection qs = HttpUtility.ParseQueryString(queryString);
        DateTime? startTime = DateTime.TryParse(qs["startTime"], out var st) ? st : null;
        DateTime? endTime = DateTime.TryParse(qs["endTime"], out var et) ? et : null;
        int? userId = int.TryParse(qs["userId"], out var uid) ? uid : null;
        int page = int.TryParse(qs["page"], out var p) ? p : 1;
        int pageSize = int.TryParse(qs["pageSize"], out var ps) ? ps : 50;
        var (data, total) = _db.GetOperationLogs(startTime, endTime, userId, page, pageSize);
        return RbacApiResponse.Ok(new
        {
            success = true,
            data = data.Select(l => new
            {
                Id = l.Id,
                UserId = l.UserId,
                UserName = l.UserName,
                OperationType = l.OperationType,
                ResourceType = l.ResourceType,
                ResourceId = l.ResourceId,
                Description = l.Description,
                IsSuccess = l.IsSuccess,
                FailReason = l.FailReason,
                ClientIp = l.ClientIp,
                createTime = l.CreateTime.ToString("yyyy-MM-dd HH:mm:ss")
            }).ToList(),
            total,
            page,
            pageSize
        });
    }

    private RbacApiResponse HandleWriteLogs(string method, string queryString)
    {
        if (method != "GET")
            return RbacApiResponse.BadRequest("不支持的方法: " + method);
        NameValueCollection qs = HttpUtility.ParseQueryString(queryString);
        DateTime? startTime = DateTime.TryParse(qs["startTime"], out var st) ? st : null;
        DateTime? endTime = DateTime.TryParse(qs["endTime"], out var et) ? et : null;
        string? source = qs["source"];
        string? stationName = qs["stationName"];
        bool? isSuccess = bool.TryParse(qs["isSuccess"], out var s) ? s : null;
        int page = int.TryParse(qs["page"], out var p) ? p : 1;
        int pageSize = int.TryParse(qs["pageSize"], out var ps) ? ps : 50;
        var (data, total) = _db.GetRemoteWriteLogs(startTime, endTime, source, stationName, isSuccess, page, pageSize);
        return RbacApiResponse.Ok(new
        {
            success = true,
            data = data.Select(l => new
            {
                Id = l.Id,
                Source = l.Source,
                ClientId = l.ClientId,
                StationName = l.StationName,
                VariableName = l.VariableName,
                DataType = l.DataType,
                WriteValue = l.WriteValue,
                IsSuccess = l.IsSuccess,
                ResultMessage = l.ResultMessage,
                RequestId = l.RequestId,
                createTime = l.CreateTime.ToString("yyyy-MM-dd HH:mm:ss")
            }).ToList(),
            total,
            page,
            pageSize
        });
    }

    private RbacApiResponse HandleKeys(string method, string[] segments, string? body, (int UserId, string UserName) caller, string? clientIp)
    {
        switch (method)
        {
            case "GET":
            {
                var keys = _db.GetAllRbacApiKeys();
                return RbacApiResponse.Ok(new
                {
                    success = true,
                    data = keys.Select(k => new { k.Id, k.ApiKey, k.KeyName, k.UserId, k.IsActive, k.ExpiresAt }).ToList()
                });
            }
            case "POST":
            {
                if (string.IsNullOrEmpty(body))
                    return RbacApiResponse.BadRequest("请求体不能为空");
                RbacApiKey? key = JsonSerializer.Deserialize<RbacApiKey>(body, _jsonOptions);
                if (key == null || string.IsNullOrEmpty(key.KeyName))
                    return RbacApiResponse.BadRequest("keyName 不能为空");
                key.ApiKey = Guid.NewGuid().ToString("N");
                key.Id = _db.AddRbacApiKey(key);
                LogOperation(caller, "create", "apiKey", key.Id.ToString(), "创建 API Key: " + key.KeyName, isSuccess: true, null, clientIp);
                return RbacApiResponse.Created(new { success = true, data = new { key.Id, key.ApiKey, key.KeyName } });
            }
            case "PUT":
            {
                if (segments.Length >= 3 && int.TryParse(segments[2], out var keyId))
                {
                    if (string.IsNullOrEmpty(body))
                        return RbacApiResponse.BadRequest("请求体不能为空");
                    if (!JsonSerializer.Deserialize<JsonElement>(body, _jsonOptions).TryGetProperty("isActive", out var value))
                        return RbacApiResponse.BadRequest("请提供 isActive 字段");
                    bool isActive = value.GetBoolean();
                    if (_db.UpdateRbacApiKeyStatus(keyId, isActive))
                    {
                        LogOperation(caller, "update", "apiKey", keyId.ToString(), $"{(isActive ? "启用" : "禁用")} API Key: id={keyId}", isSuccess: true, null, clientIp);
                        return RbacApiResponse.Ok(new { success = true, message = isActive ? "API Key 已启用" : "API Key 已禁用" });
                    }
                    return RbacApiResponse.NotFound("API Key 不存在");
                }
                return RbacApiResponse.BadRequest("请提供 API Key ID");
            }
            case "DELETE":
            {
                if (segments.Length >= 3 && int.TryParse(segments[2], out var delId))
                {
                    if (_db.DeleteRbacApiKey(delId))
                    {
                        LogOperation(caller, "delete", "apiKey", delId.ToString(), $"删除 API Key: id={delId}", isSuccess: true, null, clientIp);
                        return RbacApiResponse.Ok(new { success = true, message = "API Key 已删除" });
                    }
                    return RbacApiResponse.NotFound("API Key 不存在");
                }
                return RbacApiResponse.BadRequest("请提供 API Key ID");
            }
            default:
                return RbacApiResponse.BadRequest("不支持的方法: " + method);
        }
    }

    private RbacApiResponse HandleMqtt(string method, string[] segments, string? body, string? clientIp)
    {
        if (method != "POST" || segments.Length < 3)
        {
            return RbacApiResponse.NotFound("未知的 MQTT 接口");
        }
        return segments[2] switch
        {
            "auth" => HandleMqttAuth(body, clientIp),
            "acl" => HandleMqttAcl(body, clientIp),
            _ => RbacApiResponse.NotFound("未知的 MQTT 接口")
        };
    }

    private RbacApiResponse HandleMqttAuth(string? body, string? clientIp)
    {
        if (string.IsNullOrEmpty(body))
            return RbacApiResponse.Ok(new { result = "deny" });
        MqttAuthRequest? req = JsonSerializer.Deserialize<MqttAuthRequest>(body, _jsonOptions);
        if (req == null || string.IsNullOrEmpty(req.Username) || string.IsNullOrEmpty(req.Password))
            return RbacApiResponse.Ok(new { result = "deny" });
        if (_db.ValidateApiKey(req.Password) == null)
        {
            _db.AddOperationLog(new RbacOperationLog
            {
                UserId = 0,
                UserName = req.Username,
                OperationType = "mqtt:auth",
                ResourceType = "mqtt",
                Description = "MQTT 认证失败: 无效的 API Key",
                IsSuccess = false,
                FailReason = "无效的 API Key",
                ClientIp = clientIp
            });
            return RbacApiResponse.Ok(new { result = "deny" });
        }
        RbacUser? user = _db.GetRbacUserByExternalId(req.Username);
        if (user == null || !user.IsActive)
        {
            _db.AddOperationLog(new RbacOperationLog
            {
                UserId = 0,
                UserName = req.Username,
                OperationType = "mqtt:auth",
                ResourceType = "mqtt",
                Description = "MQTT 认证失败: 用户不存在或已禁用",
                IsSuccess = false,
                FailReason = "用户不存在或已禁用",
                ClientIp = clientIp
            });
            return RbacApiResponse.Ok(new { result = "deny" });
        }
        bool is_superuser = _db.GetUserRoles(user.Id).Any(r => r.RoleName == "Administrator");
        _db.AddOperationLog(new RbacOperationLog
        {
            UserId = user.Id,
            UserName = user.UserName,
            OperationType = "mqtt:auth",
            ResourceType = "mqtt",
            Description = "MQTT 认证成功",
            IsSuccess = true,
            ClientIp = clientIp
        });
        return RbacApiResponse.Ok(new { result = "allow", is_superuser });
    }

    private RbacApiResponse HandleMqttAcl(string? body, string? clientIp)
    {
        if (string.IsNullOrEmpty(body))
            return RbacApiResponse.Ok(new { result = "deny" });
        MqttAclRequest? req = JsonSerializer.Deserialize<MqttAclRequest>(body, _jsonOptions);
        if (req == null || string.IsNullOrEmpty(req.Username) || string.IsNullOrEmpty(req.Topic))
            return RbacApiResponse.Ok(new { result = "deny" });
        string[] topicParts = req.Topic.Split('/');
        if (topicParts.Length < 2 || topicParts[0] != "plc")
            return RbacApiResponse.Ok(new { result = "deny" });
        string action = req.Action?.ToLower() ?? "";
        string permissionCode;
        if (topicParts.Length == 2 && topicParts[1] == "operatorMessages" && action == "subscribe")
        {
            permissionCode = "plc:read";
        }
        else if (topicParts.Length < 4)
        {
            return RbacApiResponse.Ok(new { result = "deny" });
        }
        else
        {
            string lastPart = topicParts[^1];
            if (action == "subscribe" && lastPart == "data")
                permissionCode = "plc:read";
            else if (action == "subscribe" && lastPart == "writeResult")
                permissionCode = "plc:read";
            else if (action == "publish" && lastPart == "write")
                permissionCode = "plc:write";
            else
                return RbacApiResponse.Ok(new { result = "deny" });
        }

        bool allowed = _db.CheckPermission(req.Username, permissionCode);
        if (!allowed)
        {
            RbacUser? user = _db.GetRbacUserByExternalId(req.Username);
            _db.AddOperationLog(new RbacOperationLog
            {
                UserId = user?.Id ?? 0,
                UserName = user?.UserName ?? req.Username,
                OperationType = "mqtt:acl",
                ResourceType = "mqtt",
                ResourceId = req.Topic,
                Description = $"MQTT ACL 拒绝: {action} {req.Topic}，需要 {permissionCode} 权限",
                IsSuccess = false,
                FailReason = "缺少 " + permissionCode + " 权限",
                ClientIp = clientIp
            });
        }
        return RbacApiResponse.Ok(new { result = allowed ? "allow" : "deny" });
    }

    private static bool IsManagementResource(string resource)
    {
        return resource switch
        {
            "roles" or "users" or "authorizations" or "keys" => true,
            _ => false
        };
    }

    private bool HasManagePermission(string? apiKey)
    {
        if (string.IsNullOrEmpty(apiKey))
            return true;
        RbacApiKey? rbacApiKey = _db.ValidateApiKey(apiKey);
        if (rbacApiKey == null)
            return false;
        if (!rbacApiKey.UserId.HasValue)
            return true;
        RbacUser? user = _db.GetRbacUserById(rbacApiKey.UserId.Value);
        if (user == null || !user.IsActive)
            return false;
        return _db.CheckPermission(user.ExternalUserId, "user:manage");
    }
}
