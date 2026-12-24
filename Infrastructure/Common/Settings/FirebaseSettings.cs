namespace Infrastructure.Common.Settings;

public class FirebaseSettings
{
    public const string DefaultFile = "firebase-adminsdk.json";

    /// <summary>The key of the service account. A relative path starts at the folder of the application.</summary>
    public string? CredentialFile { get; set; }
}
