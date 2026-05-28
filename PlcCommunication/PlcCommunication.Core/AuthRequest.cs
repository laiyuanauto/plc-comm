namespace PlcCommunication.Core
{
    public class AuthRequest
    {
        public string Type { get; set; } = "auth";

        public string Username { get; set; } = string.Empty;

        public string ApiKey { get; set; } = string.Empty;
    }
}
