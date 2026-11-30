using System.Text.Json;
using AskVest.SharedKernel;

namespace AskVest.Api;

internal sealed class DuplicatePropertyCheckMiddleware(RequestDelegate next)
{
    private static readonly HashSet<string> _jsonMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "POST", "PUT", "PATCH",
    };

    public async Task InvokeAsync(HttpContext context)
    {
        if (_jsonMethods.Contains(context.Request.Method)
            && context.Request.ContentType?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true
            && context.Request.ContentLength is > 0)
        {
            context.Request.EnableBuffering();
            JsonDocument? document = null;
            try
            {
                document = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            }
            catch (JsonException)
            {
                // Malformed JSON is the model binder's problem; it answers
                // request.malformed. Skipping the duplicate check keeps one
                // error shape for every bad body.
            }

            context.Request.Body.Position = 0;
            var duplicate = document is null ? null : FindDuplicate(document.RootElement);
            document?.Dispose();
            if (duplicate is not null)
            {
                await ApiResults.WriteAsync(
                    context,
                    StatusCodes.Status400BadRequest,
                    "The request is not valid.",
                    null,
                    new ApiError(
                        ErrorCodes.ValidationFailed,
                        [new ApiErrorDetail("$", $"Duplicate property '{duplicate}'.")]));
                return;
            }
        }

        await next(context);
    }

    private static string? FindDuplicate(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                {
                    return property.Name;
                }

                var nested = FindDuplicate(property.Value);
                if (nested is not null)
                {
                    return nested;
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                var nested = FindDuplicate(item);
                if (nested is not null)
                {
                    return nested;
                }
            }
        }

        return null;
    }
}
