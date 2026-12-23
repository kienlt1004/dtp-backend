namespace Api.Media;

public class MediaOptions
{
    public const string SectionKey = "Environment:Media";

    public int MaxFiles { get; set; } = 10;
    public long MaxImageBytes { get; set; } = 10 * 1024 * 1024;
    public long MaxVideoBytes { get; set; } = 25 * 1024 * 1024;
}
