using Azure.Monitor.OpenTelemetry.Exporter;
using EdiFabric.Api.Azure.DotNet;
using EdiFabric.Api.DotNet;
using Microsoft.Azure.Functions.Worker.OpenTelemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;

var host = new HostBuilder()
                .ConfigureFunctionsWebApplication()
                .ConfigureServices(s =>
                {
                    //  Sends logs, traces and metrics to Application Insights when the Function App has one.
                    if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("APPLICATIONINSIGHTS_CONNECTION_STRING")))
                        s.AddOpenTelemetry().UseFunctionsWorkerDefaults().UseAzureMonitorExporter();
                })
                .Build();

if (string.IsNullOrEmpty(Configuration.ApiKey))
    throw new Exception("No ApiKey configuration.");

//  The template class libraries in the templates folder, if there are any, then the template packages, and the license.
var workerDirectory = Path.GetDirectoryName(typeof(Configuration).Assembly.Location);
if (string.IsNullOrEmpty(workerDirectory))
    workerDirectory = AppContext.BaseDirectory;

var templates = string.IsNullOrWhiteSpace(Configuration.TemplatesPath) ? Path.Combine(workerDirectory, "templates") : Configuration.TemplatesPath;
EdiServices.Init(Configuration.ApiKey, templates);

host.Run();
