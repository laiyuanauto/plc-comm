using System.Data.OleDb;

namespace WinCCAlarmViewer
{
    /// <summary>
    /// WinCC 报警服务，通过 WinCCOLEDBProvider 查询 WinCC 报警/操作员消息
    /// </summary>
    public class WinCCAlarmService
    {
        public string Server { get; set; } = ".\\WINCC";
        public string Catalog { get; set; } = "";
        public string View { get; set; } = "AlgViewChs";

        private string BuildConnectionString()
        {
            return $"Provider=WinCCOLEDBProvider.1;Catalog={Catalog};Data Source={Server};Connect Timeout=30;";
        }

        private string BuildSql()
        {
            return "ALARMVIEW:SELECT * FROM " + View;
        }

        public async Task<(List<AlarmRecord> Records, string ServerVersion)> QueryAlarmsAsync()
        {
            return await Task.Run(() =>
            {
                var records = new List<AlarmRecord>();
                var connectionString = BuildConnectionString();
                var sql = BuildSql();

                using var conn = new OleDbConnection(connectionString);
                conn.Open();
                string serverVersion = conn.ServerVersion ?? "";

                using var cmd = new OleDbCommand(sql, conn);
                cmd.CommandTimeout = 60;

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    records.Add(new AlarmRecord
                    {
                        MsgNr = GetInt(reader, "MsgNr"),
                        State = GetInt(reader, "State"),
                        DateTime = GetDateTime(reader, "DateTime").AddHours(8.0),
                        Ms = GetInt(reader, "Ms"),
                        Instance = GetString(reader, "Instance"),
                        Flags1 = GetInt(reader, "Flags1"),
                        PValue1 = GetDouble(reader, "PValue1"),
                        PValue2 = GetDouble(reader, "PValue2"),
                        PValue3 = GetDouble(reader, "PValue3"),
                        PValue4 = GetDouble(reader, "PValue4"),
                        PValue5 = GetDouble(reader, "PValue5"),
                        PValue6 = GetDouble(reader, "PValue6"),
                        PValue7 = GetDouble(reader, "PValue7"),
                        PValue8 = GetDouble(reader, "PValue8"),
                        PValue9 = GetDouble(reader, "PValue9"),
                        PValue10 = GetDouble(reader, "PValue10"),
                        Computername = GetString(reader, "Computername"),
                        Application = GetString(reader, "Application"),
                        Comment = GetString(reader, "Comment"),
                        Username = GetString(reader, "Username"),
                        Counter = GetLong(reader, "Counter"),
                        TimeDiff = GetInt(reader, "TimeDiff"),
                        Classname = GetString(reader, "Classname"),
                        Typename = GetString(reader, "Typename"),
                        Class = GetInt(reader, "Class"),
                        Type = GetInt(reader, "Type"),
                        Text1 = GetString(reader, "Text1"),
                        Text2 = GetString(reader, "Text2"),
                        Text3 = GetString(reader, "Text3"),
                        Text4 = GetString(reader, "Text4"),
                        Text5 = GetString(reader, "Text5"),
                        Text6 = GetString(reader, "Text6"),
                        Text7 = GetString(reader, "Text7"),
                        Text8 = GetString(reader, "Text8"),
                        Text9 = GetString(reader, "Text9"),
                        Text10 = GetString(reader, "Text10"),
                        AG_NR = GetInt(reader, "AG_NR"),
                        CPU_NR = GetInt(reader, "CPU_NR"),
                        Priority = GetInt(reader, "Priority"),
                        InfoText = GetString(reader, "InfoText"),
                        TxtCame = GetString(reader, "TxtCame"),
                        TxtWent = GetString(reader, "TxtWent"),
                        TxtCameNWent = GetString(reader, "TxtCameNWent"),
                        TxtAck = GetString(reader, "TxtAck"),
                        AlarmTag = GetInt(reader, "AlarmTag"),
                        AckType = GetInt(reader, "AckType"),
                        Servername = GetString(reader, "Servername")
                    });
                }
                return (Records: records, ServerVersion: serverVersion);
            });
        }

        private static int GetInt(OleDbDataReader reader, string name)
        {
            try { int ordinal = reader.GetOrdinal(name); return !reader.IsDBNull(ordinal) ? Convert.ToInt32(reader.GetValue(ordinal)) : 0; }
            catch { return 0; }
        }

        private static long GetLong(OleDbDataReader reader, string name)
        {
            try { int ordinal = reader.GetOrdinal(name); return !reader.IsDBNull(ordinal) ? Convert.ToInt64(reader.GetValue(ordinal)) : 0L; }
            catch { return 0L; }
        }

        private static double GetDouble(OleDbDataReader reader, string name)
        {
            try { int ordinal = reader.GetOrdinal(name); return !reader.IsDBNull(ordinal) ? Convert.ToDouble(reader.GetValue(ordinal)) : 0.0; }
            catch { return 0.0; }
        }

        private static string GetString(OleDbDataReader reader, string name)
        {
            try { int ordinal = reader.GetOrdinal(name); return !reader.IsDBNull(ordinal) ? (reader.GetValue(ordinal).ToString() ?? "") : ""; }
            catch { return ""; }
        }

        private static DateTime GetDateTime(OleDbDataReader reader, string name)
        {
            try { int ordinal = reader.GetOrdinal(name); return !reader.IsDBNull(ordinal) ? Convert.ToDateTime(reader.GetValue(ordinal)) : DateTime.MinValue; }
            catch { return DateTime.MinValue; }
        }
    }
}
