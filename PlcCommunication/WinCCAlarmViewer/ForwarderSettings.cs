namespace WinCCAlarmViewer
{
    public class ForwarderSettings
    {
        public int TcpPort { get; set; } = 8893;

        public int CollectionIntervalMs { get; set; } = 1000;

        public int WorkerCount { get; set; } = 8;

        public bool ChangeDetection { get; set; } = true;

        public int ChunkSize { get; set; } = 1000;

        public List<WinccTagConfig> Tags { get; set; } = new List<WinccTagConfig>();
    }
}
