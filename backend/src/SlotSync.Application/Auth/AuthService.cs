using SlotSync.Application.Access;
using System.ComponentModel.DataAnnotations;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using SlotSync.Application.Common;
using SlotSync.Domain.Access;
using SlotSync.Domain.Entities;
using SlotSync.Domain.Exceptions;

namespace SlotSync.Application.Auth;

public record RegisterRequest(
    [Required, StringLength(100, MinimumLength = 2)] string FullName,
    [Required, EmailAddress, StringLength(256)] string Email,
    [Required, StringLength(128, MinimumLength = 8)] string Password,
    bool IsHost = false);

public record LoginRequest([Required, EmailAddress] string Email, [Required] string Password);

public record UserDto(Guid Id, string FullName, string Email, bool IsActive, DateTime CreatedAtUtc, List<string> Roles, List<int> WarehouseIds);

// The signed-in user plus their effective permissions: the frontend builds its menu from this.
public record MeDto(Guid Id, string FullName, string Email, bool IsActive, DateTime CreatedAtUtc, List<string> Roles, List<string> Permissions);

public record AuthResponse(string AccessToken, DateTime ExpiresAtUtc, MeDto User);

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

        // Self-registration can only ever produce Member or Workspace Host. Staff roles are granted by admins.
        var roleName = request.IsHost ? SystemRoles.WorkspaceHost : SystemRoles.Member;
        var roleId = await db.Roles.Where(r => r.Name == roleName).Select(r => r.Id).FirstAsync(ct);

        var now = clock.UtcNow();
        var user = new User
        {
            FullName = request.FullName.Trim(),
            Email = email,
            PasswordHash = hasher.Hash(request.Password),
            CreatedAtUtc = now,
            Roles = [new UserRoleAssignment { RoleId = roleId }],
        };
        db.Users.Add(user);
        db.Audit(user.Id, "user.registered", nameof(User), user.Id, now, roleName);
        await db.SaveChangesAsync(ct);
        return await IssueAsync(user, ct);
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
        return await IssueAsync(user, ct);
    }

    public Task<MeDto> MeAsync(CancellationToken ct) => LoadMe(currentUser.RequireId(), ct);

    private async Task<AuthResponse> IssueAsync(User user, CancellationToken ct)
    {
        var (token, expires) = tokens.CreateToken(user);
        return new AuthResponse(token, expires, await LoadMe(user.Id, ct));
    }

    private async Task<MeDto> LoadMe(Guid id, CancellationToken ct)
    {
        var u = await db.Users.AsNoTracking().Where(x => x.Id == id)
                    .Select(x => new { x.Id, x.FullName, x.Email, x.IsActive, x.CreatedAtUtc }).FirstOrDefaultAsync(ct)
                ?? throw new NotFoundException(nameof(User), id);
        return new MeDto(u.Id, u.FullName, u.Email, u.IsActive, u.CreatedAtUtc,
            await AccessService.RoleNamesAsync(db, id, ct), await AccessService.PermissionCodesAsync(db, id, ct));
    }

    // Expression = translated to SQL inside Select() (roles come back via a JOIN, no N+1).
    internal static readonly Expression<Func<User, UserDto>> ToDto =
        u => new UserDto(u.Id, u.FullName, u.Email, u.IsActive, u.CreatedAtUtc, u.Roles.Select(r => r.Role.Name).OrderBy(n => n).ToList(),
            u.Warehouses.Select(w => w.WarehouseId).OrderBy(w => w).ToList());
}
