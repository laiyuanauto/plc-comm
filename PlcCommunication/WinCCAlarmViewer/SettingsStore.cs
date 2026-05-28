using Microsoft.Data.Sqlite;

namespace WinCCAlarmViewer
{
    /// <summary>
    /// 基于 SQLite 的键值对设置存储，持久化保存应用配置
    /// </summary>
    public class SettingsStore
    {
        private readonly string _connectionString;

        private bool _initialized;

        public SettingsStore()
        {
            var dbPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.db");
            _connectionString = $"Data Source={dbPath}";
            try
            {
                InitializeDatabase();
                _initialized = true;
            }
            catch
            {
                // 数据库损坏、文件被占用、权限不足等情况下降级为内存默认值
                _initialized = false;
            }
        }

        private void InitializeDatabase()
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS Settings (
                    Key TEXT PRIMARY KEY,
                    Value TEXT NOT NULL
                )";
            cmd.ExecuteNonQuery();
        }

        public string? Get(string key)
        {
            if (!_initialized) return null;
            try
            {
                using var conn = new SqliteConnection(_connectionString);
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT Value FROM Settings WHERE Key = @key";
                cmd.Parameters.AddWithValue("@key", key);
                return cmd.ExecuteScalar() as string;
            }
            catch { return null; }
        }

        public string Get(string key, string defaultValue)
        {
            return Get(key) ?? defaultValue;
        }

        public int GetInt(string key, int defaultValue)
        {
            var value = Get(key);
            return int.TryParse(value, out var result) ? result : defaultValue;
        }

        public bool GetBool(string key, bool defaultValue)
        {
            var value = Get(key);
            return bool.TryParse(value, out var result) ? result : defaultValue;
        }

        public void Set(string key, string value)
        {
            if (!_initialized) return;
            try
            {
                using var conn = new SqliteConnection(_connectionString);
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    INSERT INTO Settings (Key, Value) VALUES (@key, @value)
                    ON CONFLICT(Key) DO UPDATE SET Value = @value";
                cmd.Parameters.AddWithValue("@key", key);
                cmd.Parameters.AddWithValue("@value", value);
                cmd.ExecuteNonQuery();
            }
            catch { }
        }

        public void Set(string key, int value) => Set(key, value.ToString());
        public void Set(string key, bool value) => Set(key, value.ToString());
    }
}
