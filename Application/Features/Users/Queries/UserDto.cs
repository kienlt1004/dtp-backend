namespace Application.Features.Users.Queries;

/// <summary>With properties instead of a constructor, so that the filters of clients can be translated to SQL.</summary>
public record UserDto
{
    public string Id { get; init; } = null!;
    public string UserName { get; init; } = null!;
    public string Email { get; init; } = null!;
    public string CompanyName { get; init; } = null!;
    public string RoleName { get; init; } = null!;
    public bool IsActive { get; init; }
}
