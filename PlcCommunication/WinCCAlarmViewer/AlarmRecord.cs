namespace WinCCAlarmViewer
{
    /// <summary>
    /// WinCC 报警记录数据模型
    /// </summary>
    public class AlarmRecord
    {
        public int MsgNr { get; set; }
        public int State { get; set; }

        public string StateText => State switch
        {
            1 => "产生",
            2 => "消失",
            3 => "已确认",
            _ => State.ToString(),
        };

        public DateTime DateTime { get; set; }
        public int Ms { get; set; }
        public string? Instance { get; set; }
        public int Flags1 { get; set; }
        public double PValue1 { get; set; }
        public double PValue2 { get; set; }
        public double PValue3 { get; set; }
        public double PValue4 { get; set; }
        public double PValue5 { get; set; }
        public double PValue6 { get; set; }
        public double PValue7 { get; set; }
        public double PValue8 { get; set; }
        public double PValue9 { get; set; }
        public double PValue10 { get; set; }
        public string? Computername { get; set; }
        public string? Application { get; set; }
        public string? Comment { get; set; }
        public string? Username { get; set; }
        public long Counter { get; set; }
        public int TimeDiff { get; set; }
        public string? Classname { get; set; }
        public string? Typename { get; set; }
        public int Class { get; set; }
        public int Type { get; set; }
        public string? Text1 { get; set; }
        public string? Text2 { get; set; }
        public string? Text3 { get; set; }
        public string? Text4 { get; set; }
        public string? Text5 { get; set; }
        public string? Text6 { get; set; }
        public string? Text7 { get; set; }
        public string? Text8 { get; set; }
        public string? Text9 { get; set; }
        public string? Text10 { get; set; }
        public int AG_NR { get; set; }
        public int CPU_NR { get; set; }
        public int Priority { get; set; }
        public string? InfoText { get; set; }
        public string? TxtCame { get; set; }
        public string? TxtWent { get; set; }
        public string? TxtCameNWent { get; set; }
        public string? TxtAck { get; set; }
        public int AlarmTag { get; set; }
        public int AckType { get; set; }
        public string? Servername { get; set; }
    }
}
