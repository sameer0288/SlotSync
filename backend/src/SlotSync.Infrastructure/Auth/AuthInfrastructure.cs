using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using SlotSync.Application.Common;
using SlotSync.Domain.Entities;

namespace SlotSync.Infrastructure.Auth;

public class JwtOptions
{
    public string Issuer { get; set; } = "SlotSync";
    public string Audience { get; set; } = "SlotSync";
    public string Key { get; set; } = ""; // >= 32 bytes. Comes from env var Jwt__Key in production, never from git.
    public int ExpiryMinutes { get; set; } = 120;
}

// ASP.NET Core Identity's hasher: PBKDF2 with HMAC-SHA512, random salt, 100k iterations, versioned format.
public class PasswordHasher : IPasswordHasher
{
    private readonly PasswordHasher<User> _inner = new();
    private static readonly User Dummy = new();

    public string Hash(string password) => _inner.HashPassword(Dummy, password);

    public bool Verify(string hash, string password) =>
        _inner.VerifyHashedPassword(Dummy, hash, password) != PasswordVerificationResult.Failed;
}

public class TokenService(IOptions<JwtOptions> options, TimeProvider clock) : ITokenService
{
    public (string Token, DateTime ExpiresAtUtc) CreateToken(User user)
    {
        var o = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var expires = now.AddMinutes(o.ExpiryMinutes);

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = o.Issuer,
            Audience = o.Audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = expires,
            // Claims = facts about the user, readable by anyone holding the token (signed, NOT encrypted). No secrets here.
            // No roles/permissions: those are loaded per request so a role change or deactivation applies within 60 s.
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.Email, user.Email),
                new Claim(JwtRegisteredClaimNames.Name, user.FullName),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            ]),
            SigningCredentials = new SigningCredentials(SigningKey(o.Key), SecurityAlgorithms.HmacSha256),
        };
        return (new JsonWebTokenHandler().CreateToken(descriptor), expires);
    }

    public static SymmetricSecurityKey SigningKey(string key)
    {
        if (Encoding.UTF8.GetByteCount(key) < 32)
            throw new InvalidOperationException("Jwt:Key must be at least 32 bytes. Set the Jwt__Key environment variable.");
        return new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key));
    }
}
