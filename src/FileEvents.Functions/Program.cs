using FileEvents.Functions.Services;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = FunctionsApplication.CreateBuilder(args);

builder.Services
    .AddApplicationInsightsTelemetryWorkerService()
    .ConfigureFunctionsApplicationInsights();

// The App Insights worker SDK adds a rule that drops everything below Warning. Remove it so our
// Information logs (Queued/Processed) reach the traces table too. (Custom events are not affected.)
builder.Logging.Services.Configure<LoggerFilterOptions>(options =>
{
    var rule = options.Rules.FirstOrDefault(r =>
        r.ProviderName == "Microsoft.Extensions.Logging.ApplicationInsights.ApplicationInsightsLoggerProvider");
    if (rule is not null)
    {
        options.Rules.Remove(rule);
    }
});

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<StorageClients>();
builder.Services.AddSingleton<ExternalApiKeyProvider>();
builder.Services.AddSingleton<FileRules>();
builder.Services.AddSingleton<FileTelemetry>();

builder.Build().Run();
