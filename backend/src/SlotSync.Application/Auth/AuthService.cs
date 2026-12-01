using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using SlotSync.Application.Common;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Enums;
using SlotSync.Domain.Exceptions;

namespace SlotSync.Application.Auth;

public record RegisterRequest(
    [Required, StringLength(100, MinimumLength = 2)] string FullName,
    [Required, EmailAddress, StringLength(256)] string Email,
    [Required, StringLength(128, MinimumLength = 8)] string Password,
    bool IsHost = false);

public record LoginRequest([Required, EmailAddress] string Email, [Required] string Password);

public record UserDto(Guid Id, string FullName, string Email, UserRole Role, bool IsActive, DateTime CreatedAtUtc);

public record AuthResponse(string AccessToken, DateTime ExpiresAtUtc, UserDto User);

public class AuthService(IAppDbContext db, IPasswordHasher hasher, ITokenService tokens, TimeProvider clock, ICurrentUser currentUser)
{
    // Hash of a random string, used so "unknown email" takes as long as "wrong password" (no user enumeration by timing).
    private static string? _dummyHash;

    public async Task<AuthResponse> RegisterAsync(RegisterRequest request, CancellationToken ct)
    {
        if (!request.Password.Any(char.IsLetter) || !request.Password.Any(char.IsDigit))
            throw new DomainException("Password must contain at least one letter and one digit.");

        var email = request.Email.Trim().ToLowerInvariant();
        if (await db.Users.AnyAsync(u => u.Email == email, ct))
            throw new ConflictException("An account with this email already exists.");

        var now = clock.UtcNow();
        var user = new User
        {
            FullName = request.FullName.Trim(),
            Email = email,
            PasswordHash = hasher.Hash(request.Password),
            Role = request.IsHost ? UserRole.Host : UserRole.Member, // nobody can self-register as Admin
            CreatedAtUtc = now,
        };
        db.Users.Add(user);
        db.Audit(user.Id, "user.registered", nameof(User), user.Id, now);
        await db.SaveChangesAsync(ct);
        return Issue(user);
    }

    public async Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken ct)
    {
        var email = request.Email.Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);

        if (user is null)
        {
            hasher.Verify(_dummyHash ??= hasher.Hash(Guid.NewGuid().ToString()), request.Password);
            throw new AuthenticationFailedException("Invalid email or password.");
        }
        if (!hasher.Verify(user.PasswordHash, request.Password))
            throw new AuthenticationFailedException("Invalid email or password.");
        if (!user.IsActive)
            throw new ForbiddenException("This account has been deactivated.");

        db.Audit(user.Id, "user.login", nameof(User), user.Id, clock.UtcNow());
        await db.SaveChangesAsync(ct);
        return Issue(user);
    }

    public async Task<UserDto> MeAsync(CancellationToken ct)
    {
        var id = currentUser.RequireId();
        return await db.Users.AsNoTracking().Where(u => u.Id == id).Select(ToDto).FirstOrDefaultAsync(ct)
               ?? throw new NotFoundException(nameof(User), id);
    }

    private AuthResponse Issue(User user)
    {
        var (token, expires) = tokens.CreateToken(user);
        return new AuthResponse(token, expires, MapUser(user));
    }

    // Expression = translatable to SQL inside Select(); MapUser = the same mapping compiled once for in-memory objects.
    internal static readonly System.Linq.Expressions.Expression<Func<User, UserDto>> ToDto =
        u => new UserDto(u.Id, u.FullName, u.Email, u.Role, u.IsActive, u.CreatedAtUtc);
    internal static readonly Func<User, UserDto> MapUser = ToDto.Compile();
}
