using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace CineFind.Api;

public sealed class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> log, IProblemDetailsService problems)
    : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception ex, CancellationToken ct)
    {
        if (ex is OperationCanceledException && http.RequestAborted.IsCancellationRequested)
        {
            http.Response.StatusCode = 499;   // client went away; nothing to report
            return true;
        }

        var unavailable = ex is HttpRequestException or NpgsqlException or TimeoutException or OperationCanceledException;
        var status = unavailable ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status500InternalServerError;
        var title = unavailable
            ? "A backing service is unavailable. Try again shortly."
            : "An unexpected error occurred.";

        // Path only: never the query string (it holds the user's search text).
        log.LogError(ex, "Unhandled {ExceptionType} on {Method} {Path}",
            ex.GetType().Name, http.Request.Method, http.Request.Path);

        http.Response.StatusCode = status;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails = new ProblemDetails { Status = status, Title = title }
        });
    }
}