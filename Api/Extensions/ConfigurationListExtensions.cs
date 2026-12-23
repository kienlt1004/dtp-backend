namespace Api.Extensions;

public static class ConfigurationListExtensions
{
    /// <summary>Reads a JSON array, or one comma separated value, which is easier to set as an environment variable.</summary>
    public static string[] GetList(this IConfiguration configuration, string key)
    {
        var section = configuration.GetSection(key);
        var values = string.IsNullOrWhiteSpace(section.Value)
            ? section.Get<string[]>() ?? []
            : section.Value.Split(',');

        return values.Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
    }
}
