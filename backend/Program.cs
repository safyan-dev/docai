using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using DocAI.Api;
using DocAI.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDocAI(builder.Configuration);
builder.Services.AddHealthChecks();
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));
var app = builder.Build();

app.Use(async (context, next) =>
{
    var stopwatch = Stopwatch.StartNew();
    try
    {
        await next();
    }
    finally
    {
        app.Logger.LogInformation(
            "{Method} {Path} -> {StatusCode} in {ElapsedMs} ms",
            context.Request.Method, context.Request.Path, context.Response.StatusCode, stopwatch.ElapsedMilliseconds);
    }
});

app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
    await context.Response.WriteAsJsonAsync(new { error = error?.Message ?? "Unexpected server error" });
}));

app.UseCors();

app.MapDocAIApi();

app.MapGet("/", () => Results.Redirect("/health"));
app.MapHealthChecks("/health");

app.Run("http://localhost:5080");

public partial class Program { }