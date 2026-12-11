namespace TimeTrace.Core;

public enum ModelProvider { None, Ollama, Cloud }
public enum ModelTask { Vision, Report }

public sealed record ModelProfile(ModelProvider Provider, string Endpoint, string Model,
    bool LocalOnlyConfirmed = false, Guid? CredentialId = null, bool TestPassed = false, bool ManagedLocally = false)
{
    public static ModelProfile Unconfigured { get; } = new(ModelProvider.None, "", "");
    public bool CloudReportAllowed { get; init; }
}

public sealed record ModelSettings(ModelProfile Vision, ModelProfile Report)
{
    public static ModelSettings Empty { get; } = new(ModelProfile.Unconfigured, ModelProfile.Unconfigured);
}
