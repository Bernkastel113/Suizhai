namespace Suizhai.Core.Settings;

public sealed record TranslationSettings
{
    public bool Enabled { get; init; }
    public string Endpoint { get; init; } = "https://api.openai.com/v1";
    public string Model { get; init; } = "";
    public string TargetLanguage { get; init; } = "简体中文";
    public string EncryptedKey { get; init; } = "";
}
