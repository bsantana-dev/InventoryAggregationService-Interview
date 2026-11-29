using InventoryAggregation.Api;
using InventoryAggregation.Api.Endpoints;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddInventoryAggregation(builder.Configuration);
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<UnhandledExceptionHandler>();
builder.Services.AddHealthChecks();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

app.MapInventoryEndpoints();
app.MapHealthChecks("/health");

app.Run();

// Exposed for WebApplicationFactory in the integration tests.
public partial class Program;
