using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ProcessEngine.Application.Ports;
using ProcessEngine.Infrastructure.Local;
using ProcessEngine.Infrastructure.Metagraph;

namespace ProcessEngine.Infrastructure;

public static class StorageRegistration
{
    public static IServiceCollection AddProcessStorage(this IServiceCollection services, IConfiguration config)
    {
        var mode = config["Store:Mode"] ?? "Sqlite";
        if (mode.Equals("Metagraph", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException(MetagraphProcessStore.UnavailableMessage);

        if (!mode.Equals("Sqlite", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Unknown storage mode: {mode}");

        var path = config["Store:SqlitePath"] ?? Path.Combine("data", "bpe.db");
        return services.AddSingleton<IProcessStore>(_ => new SqliteProcessStore(path));
    }
}
