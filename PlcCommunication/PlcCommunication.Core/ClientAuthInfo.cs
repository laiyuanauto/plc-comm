namespace PlcCommunication.Core
{
    internal class ClientAuthInfo
    {
        public string Username { get; set; } = string.Empty;

        public bool IsAuthenticated { get; set; }

        public bool IsSuperuser { get; set; }
    }
}
