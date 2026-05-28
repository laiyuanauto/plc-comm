using Microsoft.Data.SqlClient;

namespace WinCCAlarmViewer
{
    /// <summary>
    /// SQL Server 同步服务，将 WinCC 报警/操作员消息同步到远程数据库
    /// </summary>
    public class SqlServerSyncService
    {
        public string RemoteServer { get; set; } = "";
        public string Database { get; set; } = "WinCCData";
        public string Username { get; set; } = "sa";
        public string Password { get; set; } = "";

        public int TotalSynced { get; private set; }
        public DateTime? LastSyncTime { get; private set; }

        private string BuildConnectionString()
        {
            return $"Server={RemoteServer};Database={Database};User Id={Username};Password={Password};TrustServerCertificate=True;Connect Timeout=10;";
        }

        public async Task EnsureTableAsync()
        {
            await using var conn = new SqlConnection(BuildConnectionString());
            await conn.OpenAsync();
            await using var cmd = new SqlCommand(@"
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name = 'WinCC_OperatorMessages')
BEGIN
    CREATE TABLE WinCC_OperatorMessages (
        Id           BIGINT IDENTITY PRIMARY KEY,
        Counter      BIGINT NOT NULL,
        MsgNr        INT,
        State        INT,
        [DateTime]   DATETIME2,
        Ms           INT,
        Text1        NVARCHAR(500),
        Text2        NVARCHAR(500),
        Text3        NVARCHAR(500),
        Classname    NVARCHAR(200),
        Typename     NVARCHAR(200),
        AlarmTag     INT,
        Priority     INT,
        Servername   NVARCHAR(100),
        SyncTime     DATETIME2 DEFAULT GETDATE()
    );
    CREATE UNIQUE INDEX UX_Counter ON WinCC_OperatorMessages (Counter);
END", conn);
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task<string> TestConnectionAsync()
        {
            await using var conn = new SqlConnection(BuildConnectionString());
            await conn.OpenAsync();
            return conn.ServerVersion;
        }

        public async Task<int> SyncRecordsAsync(List<AlarmRecord> records)
        {
            if (records.Count == 0) return 0;

            await using var conn = new SqlConnection(BuildConnectionString());
            await conn.OpenAsync();

            // 批量处理，每 100 条一个事务，减少网络往返
            int inserted = 0;
            const int batchSize = 100;

            for (int batchStart = 0; batchStart < records.Count; batchStart += batchSize)
            {
                var batch = records.Skip(batchStart).Take(batchSize).ToList();
                await using var transaction = (SqlTransaction)await conn.BeginTransactionAsync();

                try
                {
                    foreach (var record in batch)
                    {
                        try
                        {
                            await using var cmd = new SqlCommand(@"
MERGE WinCC_OperatorMessages AS target
USING (SELECT @Counter AS Counter) AS source
ON target.Counter = source.Counter
WHEN NOT MATCHED THEN
    INSERT (Counter, MsgNr, State, [DateTime], Ms, Text1, Text2, Text3,
            Classname, Typename, AlarmTag, Priority, Servername)
    VALUES (@Counter, @MsgNr, @State, @DateTime, @Ms, @Text1, @Text2, @Text3,
            @Classname, @Typename, @AlarmTag, @Priority, @Servername);", conn, transaction);

                            cmd.Parameters.AddWithValue("@Counter", record.Counter);
                            cmd.Parameters.AddWithValue("@MsgNr", record.MsgNr);
                            cmd.Parameters.AddWithValue("@State", record.State);
                            cmd.Parameters.AddWithValue("@DateTime", record.DateTime);
                            cmd.Parameters.AddWithValue("@Ms", record.Ms);
                            cmd.Parameters.AddWithValue("@Text1", (object?)record.Text1 ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@Text2", (object?)record.Text2 ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@Text3", (object?)record.Text3 ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@Classname", (object?)record.Classname ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@Typename", (object?)record.Typename ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@AlarmTag", record.AlarmTag);
                            cmd.Parameters.AddWithValue("@Priority", record.Priority);
                            cmd.Parameters.AddWithValue("@Servername", (object?)record.Servername ?? DBNull.Value);

                            inserted += await cmd.ExecuteNonQueryAsync();
                        }
                        catch (SqlException ex) when (ex.Number == 2601 || ex.Number == 2627)
                        {
                            // 重复记录，跳过
                        }
                    }

                    await transaction.CommitAsync();
                }
                catch
                {
                    try { await transaction.RollbackAsync(); } catch { }
                    throw;
                }
            }

            TotalSynced += inserted;
            LastSyncTime = DateTime.Now;
            return inserted;
        }
    }
}
