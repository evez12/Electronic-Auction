using System.Text.Json;

namespace AuctionApi.Infrastructure;

/// <summary>
/// Global safe error handling: full details go to the server log only,
/// the client receives a generic RFC 7807 problem response with a trace id.
/// </summary>
public sealed class ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> log)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        try
        {
            await next(ctx);
        }
        catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested)
        {
            // Client disconnected; nothing to report.
        }
        catch (BadHttpRequestException ex) when (!ctx.Response.HasStarted)
        {
            await WriteProblem(ctx, ex.StatusCode, "The request could not be processed.");
        }
        catch (Exception ex) when (!ctx.Response.HasStarted)
        {
            log.LogError(ex, "Unhandled exception. TraceId={TraceId} Path={Path}", ctx.TraceIdentifier, ctx.Request.Path.Value);
            await WriteProblem(ctx, StatusCodes.Status500InternalServerError, "An unexpected error occurred.");
        }
    }

    private static async Task WriteProblem(HttpContext ctx, int status, string title)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/problem+json";
        var body = JsonSerializer.Serialize(new { title, status, traceId = ctx.TraceIdentifier });
        await ctx.Response.WriteAsync(body);
    }
}
