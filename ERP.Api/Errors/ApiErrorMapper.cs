using ERP.Shared.DTOs;
using ERP.Shared.Exceptions;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using ErpValidationException = ERP.Shared.Exceptions.ValidationException;
using FluentValidationException = FluentValidation.ValidationException;

namespace ERP.Api.Errors;

/// <summary>
/// The one place that turns an exception into an HTTP status and <see cref="ApiError"/>.
/// Messages are only passed through when they are written for users (our own exceptions and
/// business-rule checks in ERP code); anything else gets a generic message so internals never leak.
/// </summary>
public static class ApiErrorMapper
{
    public const string GenericMessage = "An unexpected error occurred. Please try again or contact support.";

    public static ApiError Map(Exception exception, string? traceId = null)
    {
        var error = exception switch
        {
            FluentValidationException fv => ValidationError(fv.Errors),
            ErpValidationException v => new ApiError
            {
                Status = 400,
                ErrorCode = ApiErrorCodes.ValidationError,
                Message = v.Message,
                Errors = v.FieldErrors?.ToDictionary(e => e.Key, e => e.Value)
                    ?? (v.Errors.Count > 0 ? new Dictionary<string, string[]> { [""] = v.Errors.ToArray() } : null),
            },
            MissingMappingException mm => new ApiError
            {
                Status = mm.StatusCode, ErrorCode = mm.ErrorCode, Message = mm.Message,
                Errors = new Dictionary<string, string[]> { ["purpose"] = [mm.Purpose] },
            },
            ERPException erp => new ApiError { Status = erp.StatusCode, ErrorCode = erp.ErrorCode, Message = erp.Message },
            UnauthorizedAccessException => new ApiError
            {
                Status = 401,
                ErrorCode = ApiErrorCodes.Unauthorized,
                Message = "Your session is missing required information. Please sign in again.",
            },
            KeyNotFoundException nf => new ApiError { Status = 404, ErrorCode = ApiErrorCodes.NotFound, Message = nf.Message },
            NotImplementedException => new ApiError
            {
                Status = 501,
                ErrorCode = ApiErrorCodes.NotImplemented,
                Message = "This feature is not available yet.",
            },
            DbUpdateException db => DatabaseError(db),
            InvalidOperationException io when IsThrownByErpCode(io) => new ApiError
            {
                Status = 409,
                ErrorCode = ApiErrorCodes.BusinessRule,
                Message = io.Message,
            },
            _ => new ApiError { Status = 500, ErrorCode = ApiErrorCodes.InternalError, Message = GenericMessage },
        };

        // ERPException subclasses carry their own status; never let a 5xx expose its message.
        if (error.Status >= 500 && error.ErrorCode != ApiErrorCodes.NotImplemented)
        {
            error.Message = GenericMessage;
        }

        error.TraceId = traceId;
        return error;
    }

    private static readonly System.Text.RegularExpressions.Regex NullColumn =
        new(@"Cannot insert the value NULL into column '(?<col>[^']+)'", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// Database rule failures, told apart so users get a useful message: a missing required value (400, naming
    /// only the field), a duplicate (409), or a record still in use (409). Table names are never shown.
    /// </summary>
    private static ApiError DatabaseError(DbUpdateException exception)
    {
        var text = exception.InnerException?.Message ?? exception.Message;
        var missing = NullColumn.Match(text);
        if (missing.Success)
        {
            var field = ToCamelCasePath(missing.Groups["col"].Value);
            var column = missing.Groups["col"].Value;
            if (column.Length > 2 && column.EndsWith("Id", StringComparison.Ordinal)) column = column[..^2];
            var label = System.Text.RegularExpressions.Regex.Replace(column, "(?<=[a-z])(?=[A-Z])", " ");
            return new ApiError
            {
                Status = 400,
                ErrorCode = ApiErrorCodes.ValidationError,
                Message = $"{label} is required.",
                Errors = new Dictionary<string, string[]> { [field] = [$"{label} is required."] },
            };
        }
        if (text.Contains("duplicate key", StringComparison.OrdinalIgnoreCase) || text.Contains("UNIQUE", StringComparison.Ordinal))
            return new ApiError { Status = 409, ErrorCode = ApiErrorCodes.Conflict, Message = "A record with the same code or number already exists." };
        if (text.Contains("REFERENCE constraint", StringComparison.OrdinalIgnoreCase) || text.Contains("FOREIGN KEY", StringComparison.OrdinalIgnoreCase))
            return new ApiError { Status = 409, ErrorCode = ApiErrorCodes.Conflict, Message = "This record is linked to other records (it's still in use, or a selected record doesn't exist)." };
        return new ApiError
        {
            Status = 409,
            ErrorCode = ApiErrorCodes.Conflict,
            Message = "The change conflicts with existing data, for example a duplicate code or a record that is still in use.",
        };
    }

    public static ApiError ValidationError(IEnumerable<ValidationFailure> failures, string message = "Validation failed")
    {
        var errors = failures
            .GroupBy(f => ToCamelCasePath(f.PropertyName))
            .ToDictionary(g => g.Key, g => g.Select(f => f.ErrorMessage).Distinct().ToArray());

        return new ApiError
        {
            Status = 400,
            ErrorCode = ApiErrorCodes.ValidationError,
            Message = message,
            Errors = errors,
        };
    }

    /// <summary>"Lines[0].UnitPrice" -> "lines[0].unitPrice", matching the JSON the client sent.</summary>
    public static string ToCamelCasePath(string? propertyPath)
    {
        if (string.IsNullOrEmpty(propertyPath)) return string.Empty;
        return string.Join('.', propertyPath.Split('.').Select(segment =>
            segment.Length == 0 || char.IsLower(segment[0]) ? segment : char.ToLowerInvariant(segment[0]) + segment[1..]));
    }

    private static bool IsThrownByErpCode(Exception exception)
    {
        var assemblyName = exception.TargetSite?.DeclaringType?.Assembly.GetName().Name;
        return assemblyName is not null && assemblyName.StartsWith("ERP.", StringComparison.Ordinal);
    }
}
