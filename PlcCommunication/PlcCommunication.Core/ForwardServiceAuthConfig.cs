namespace PlcCommunication.Core
{
    public class ForwardServiceAuthConfig
    {
        public bool UseAuthentication { get; set; }

        public Func<string, string, (bool allowed, bool isSuperuser)>? AuthenticateClient { get; set; }

        public Func<string, string, bool, bool>? AuthorizeAccess { get; set; }

        public int AuthTimeoutSeconds { get; set; } = 10;
    }
}
