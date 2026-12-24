using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Application.Dtos;
using Domain.Entities;
using Infrastructure.Common.Settings;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Infrastructure.Services;

public class JwtTokenService
{
    /// <summary>Issue time in milliseconds, see <see cref="SessionService.GetIssueTimeAsync"/>.</summary>
    public const string IssuedAtClaim = "iat_ms";

    private readonly JwtSettings _jwtSettings;
    private readonly UserManager<User> _userManager;
    private readonly SessionService _sessionService;

    public JwtTokenService(IOptions<JwtSettings> jwtSettings, UserManager<User> userManager,
        SessionService sessionService)
    {
        _jwtSettings = jwtSettings.Value;
        _userManager = userManager;
        _sessionService = sessionService;
    }

    public async Task<AccessTokenResponse> GenerateTokens(User user)
    {
        var accessToken = await GenerateJwtToken(user);
        var refreshToken = await _sessionService.CreateRefreshTokenAsync(user.Id);
        var userRole = await _userManager.GetRolesAsync(user);

        var response = new AccessTokenResponse
        {
            AccessToken = accessToken,
            RefreshToken = refreshToken,
            ExpiresIn = _jwtSettings.AccessTokenExpirationMinutes * 60,
            Role = userRole.FirstOrDefault() ?? "No role"
        };
        return response;
    }

    private async Task<string> GenerateJwtToken(User user)
    {
        var userRoles = await _userManager.GetRolesAsync(user);
        var issuedAt = await _sessionService.GetIssueTimeAsync(user.Id);
        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id),
            new Claim(ClaimTypes.Name, user.UserName),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new Claim(JwtRegisteredClaimNames.Email, user.Email),
            new Claim(JwtRegisteredClaimNames.Iat, (issuedAt / 1000).ToString(), ClaimValueTypes.Integer64),
            new Claim(IssuedAtClaim, issuedAt.ToString(), ClaimValueTypes.Integer64),
            new Claim("uid", user.Id),
            new Claim("company_id", user.CompanyId.ToString() ?? "None")
        };

        claims.AddRange(userRoles.Select(role => new Claim(ClaimTypes.Role, role)));

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwtSettings.Key));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: _jwtSettings.Issuer,
            audience: _jwtSettings.Audience,
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(_jwtSettings.AccessTokenExpirationMinutes),
            signingCredentials: creds
        );

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
