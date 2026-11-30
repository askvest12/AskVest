using System.Text.RegularExpressions;
using AskVest.Modules.Identity.Contracts;
using AskVest.Modules.Identity.Domain.Enums;
using AskVest.Modules.Identity.Persistence;
using AskVest.Modules.Identity.Persistence.Entities;
using AskVest.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace AskVest.Modules.Identity.Services;

public sealed class ProfileService(
    IdentityDbContext db,
    AccountService accountService,
    SecurityEventRecorder securityEvents,
    TimeProvider timeProvider)
{
    public const int MaxAvatarBytes = 256 * 1024;

    private static readonly Error _notFound = new(
        ErrorCodes.ResourceNotFound,
        "The resource was not found.",
        ErrorType.NotFound);

    private static readonly HashSet<string> _avatarTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png",
        "image/jpeg",
        "image/webp",
    };

    private static readonly Regex _nameCharacters = new(@"^[\p{L} .'\-]{1,60}$", RegexOptions.Compiled);

    public async Task<Result<AccountProfile>> UpdateAsync(
        Guid userId,
        UpdateProfileRequest request,
        string? ip,
        string? userAgent,
        string? correlationId,
        CancellationToken cancellationToken)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
        {
            return Result.Failure<AccountProfile>(_notFound);
        }

        var invalid = ValidateNames(request);
        if (invalid is not null)
        {
            return Result.Failure<AccountProfile>(invalid);
        }

        if (request.FullName is not null)
        {
            user.FullName = NormalizeName(request.FullName);
        }

        if (request.FirstName is not null)
        {
            user.FirstName = NormalizeName(request.FirstName);
        }

        if (request.LastName is not null)
        {
            user.LastName = NormalizeName(request.LastName);
        }

        if (request.HideBalance is { } hideBalance)
        {
            user.HideBalance = hideBalance;
        }

        if (request.BaseCurrency is { } baseCurrency)
        {
            user.BaseCurrency = baseCurrency.ToUpperInvariant();
        }

        if (request.PreferredMode is { } preferredMode)
        {
            user.PreferredMode = preferredMode;
        }

        user.UpdatedAt = timeProvider.GetUtcNow();
        securityEvents.Record(SecurityEventType.ProfileUpdated, userId, ip, userAgent, correlationId);
        await db.SaveChangesAsync(cancellationToken);

        var profile = await accountService.MeAsync(userId, cancellationToken);
        return profile.IsFailure
            ? Result.Failure<AccountProfile>(profile.Error!)
            : Result<AccountProfile>.Success(profile.Value);
    }

    public async Task<Result> SetAvatarAsync(
        Guid userId,
        string? contentType,
        byte[] content,
        string? ip,
        string? userAgent,
        string? correlationId,
        CancellationToken cancellationToken)
    {
        var normalizedType = contentType?.Split(';')[0].Trim();
        if (normalizedType is null || !_avatarTypes.Contains(normalizedType) || !HasImageSignature(normalizedType, content))
        {
            return Result.Failure(new Error(
                ErrorCodes.ValidationFailed,
                "The avatar must be a PNG, JPEG or WebP image.",
                ErrorType.Validation,
                [new ValidationFailure("avatar", "Unsupported image type.")]));
        }

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
        {
            return Result.Failure(_notFound);
        }

        user.AvatarContent = content;
        user.AvatarContentType = normalizedType;
        user.UpdatedAt = timeProvider.GetUtcNow();
        securityEvents.Record(SecurityEventType.ProfileUpdated, userId, ip, userAgent, correlationId);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<AvatarImage>> GetAvatarAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await db.Users
            .Where(u => u.Id == userId)
            .Select(u => new { u.AvatarContent, u.AvatarContentType })
            .FirstOrDefaultAsync(cancellationToken);
        if (user?.AvatarContent is null || user.AvatarContentType is null)
        {
            return Result.Failure<AvatarImage>(_notFound);
        }

        return Result<AvatarImage>.Success(new AvatarImage(user.AvatarContent, user.AvatarContentType));
    }

    public async Task<Result> RemoveAvatarAsync(
        Guid userId,
        string? ip,
        string? userAgent,
        string? correlationId,
        CancellationToken cancellationToken)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
        {
            return Result.Failure(_notFound);
        }

        user.AvatarContent = null;
        user.AvatarContentType = null;
        user.UpdatedAt = timeProvider.GetUtcNow();
        securityEvents.Record(SecurityEventType.ProfileUpdated, userId, ip, userAgent, correlationId);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    private static Error? ValidateNames(UpdateProfileRequest request)
    {
        var failures = new List<ValidationFailure>();
        if (request.FullName is { Length: > 0 } && !IsName(request.FullName))
        {
            failures.Add(new ValidationFailure("fullName", "The name contains unsupported characters."));
        }

        if (request.FirstName is { Length: > 0 } && !IsName(request.FirstName))
        {
            failures.Add(new ValidationFailure("firstName", "The name contains unsupported characters."));
        }

        if (request.LastName is { Length: > 0 } && !IsName(request.LastName))
        {
            failures.Add(new ValidationFailure("lastName", "The name contains unsupported characters."));
        }

        return failures.Count == 0
            ? null
            : new Error(ErrorCodes.ValidationFailed, "The request is not valid.", ErrorType.Validation, failures);
    }

    private static bool IsName(string value) => _nameCharacters.IsMatch(value.Trim());

    private static string? NormalizeName(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private static bool HasImageSignature(string contentType, byte[] content)
    {
        if (contentType.Equals("image/png", StringComparison.OrdinalIgnoreCase))
        {
            return content.Length >= 8
                && content[0] == 0x89 && content[1] == 0x50 && content[2] == 0x4E && content[3] == 0x47;
        }

        if (contentType.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase))
        {
            return content.Length >= 3 && content[0] == 0xFF && content[1] == 0xD8 && content[2] == 0xFF;
        }

        return content.Length >= 12
            && content[0] == 'R' && content[1] == 'I' && content[2] == 'F' && content[3] == 'F'
            && content[8] == 'W' && content[9] == 'E' && content[10] == 'B' && content[11] == 'P';
    }
}

public sealed record AvatarImage(byte[] Content, string ContentType);
