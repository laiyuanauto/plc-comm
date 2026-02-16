using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace WinccForwarder
{
    class Program
    {
        static async Task Main(string[] args)
        {
            var builder = Host.CreateDefaultBuilder(args)
                .UseWindowsService(options =>
                {
                    options.ServiceName = "WinccForwarder";
                })
                .ConfigureLogging(logging =>
                {
                    logging.ClearProviders();
                    logging.AddConsole();
                    logging.AddEventLog(settings =>
                    {
                        settings.SourceName = "WinccForwarder";
                    });
                })
                .ConfigureServices(services =>
                {
                    services.AddHostedService<WinccCollectionService>();
                });

            var host = builder.Build();
            await host.RunAsync();
        }
    }
}
