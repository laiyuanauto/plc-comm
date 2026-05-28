using System.Threading.Tasks;

namespace PlcCommunication.Core;

public interface IRbacRequestHandler
{
    bool ValidateApiKey(string? apiKey);

    Task<RbacApiResponse> HandleRequestAsync(string method, string path, string? body, string? apiKey, string? clientIp);
}
