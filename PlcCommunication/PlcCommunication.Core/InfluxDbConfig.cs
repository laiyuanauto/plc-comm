namespace PlcCommunication.Core;

public class InfluxDbConfig
{
    public string Url { get; set; } = "http://localhost:8086";

    public string Token { get; set; } = string.Empty;

    public string Organization { get; set; } = string.Empty;

    public string Bucket { get; set; } = "plc_data";

    public int WriteIntervalSeconds { get; set; } = 30;
}
