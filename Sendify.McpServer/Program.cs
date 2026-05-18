using ModelContextProtocol.AspNetCore;
using Sendify.Domain.Tracking;
using Sendify.McpServer.Tools;
using Sendify.Tracking;
using Sendify.Tracking.Abstractions;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSendifyTracking();
builder.Services.AddMcpServer()
    .WithHttpTransport()
    .WithToolsFromAssembly(typeof(TrackingTools).Assembly);

var app = builder.Build();

app.MapGet("/", () => "Sendify MCP host bootstrap");

app.MapGet("/debug/fetch/{referenceNumber}", async (
    string referenceNumber,
    ITrackingFetchService fetchService,
    CancellationToken cancellationToken) =>
{
    var request = new TrackingFetchRequest(referenceNumber);
    var result = await fetchService.FetchAsync(request, cancellationToken);
    return Results.Json(result);
});

app.MapMcp("/mcp");

app.Run();
