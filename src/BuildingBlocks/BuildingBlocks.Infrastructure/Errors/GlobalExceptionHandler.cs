using System.Data.Common;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BuildingBlocks.Infrastructure.Errors;

/// <summary>
/// Turns unhandled exceptions into ProblemDetails without leaking internals.
/// </summary>
public sealed class GlobalExceptionHandler(
    IProblemDetailsService problemDetails,
    ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    private const string UniqueViolation = "23505";
    private const string ForeignKeyViolation = "23503";

    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is OperationCanceledException && context.RequestAborted.IsCancellationRequested)
        {
            return true; // the caller has gone away
        }

        var (status, title, detail) = exception switch
        {
            DbUpdateConcurrencyException => (StatusCodes.Status409Conflict, "Conflict",
                "This record was changed by someone else. Reload it and try again."),
            DbUpdateException { InnerException: DbException { SqlState: UniqueViolation } } => (StatusCodes.Status409Conflict, "Conflict",
                "A record with the same details already exists."),
            DbUpdateException { InnerException: DbException { SqlState: ForeignKeyViolation } } => (StatusCodes.Status409Conflict, "Conflict",
                "This record is linked to other records, so the change is not possible."),
            BadHttpRequestException bad => (bad.StatusCode, "Bad Request", "The request could not be read."),
            _ => (StatusCodes.Status500InternalServerError, "Server Error", "Something went wrong. Please try again later.")
        };

        if (status >= 500)
        {
            logger.LogError(exception, "Unhandled exception for {Method} {Path}", context.Request.Method, context.Request.Path);
        }
        else
        {
            logger.LogWarning(exception, "Request {Method} {Path} failed with {Status}", context.Request.Method, context.Request.Path, status);
        }

        context.Response.StatusCode = status;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = new ProblemDetails
            {
                Status = status,
                Title = title,
                Detail = detail,
                Instance = context.Request.Path,
                // Handled errors return { message }, so clients can read every error the same way
                Extensions = { ["message"] = detail }
            }
        });
    }
}
