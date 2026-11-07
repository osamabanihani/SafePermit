using System.Text.Json;

namespace SafePermit.Web.Ai;

/// <summary>Normal operation without AI: every call is refused and nothing leaves the server.</summary>
public sealed class DisabledAiProvider : IAiProvider
{
    public string Name => "disabled";
    public bool IsOperational => false;
    public Task<AiProviderResponse> CompleteAsync(AiProviderRequest request, CancellationToken cancel) =>
        throw new AiProviderException(AiFailureKind.Disabled, "AI is disabled.");
}

/// <summary>A named vendor (openai, anthropic, gemini, selfhosted) that has no adapter yet. Selecting it does not call anything; it only reports that it cannot answer.</summary>
public sealed class NotImplementedAiProvider(string name) : IAiProvider
{
    public string Name { get; } = name;
    public bool IsOperational => false;
    public Task<AiProviderResponse> CompleteAsync(AiProviderRequest request, CancellationToken cancel) =>
        throw new AiProviderException(AiFailureKind.NotImplemented, $"No adapter for '{Name}' has been built or evaluated yet.");
}

/// <summary>
/// Deterministic provider for automated tests and local development. Its output is a labelled fixture, never safety advice. It performs no network call and the
/// answer can be scripted per test.
/// </summary>
public sealed class MockAiProvider(Func<AiProviderRequest, string>? script = null, TimeSpan? delay = null) : IAiProvider
{
    public const string FixtureNotice = "MOCK FIXTURE - not safety advice";
    private readonly Func<AiProviderRequest, string> _script = script ?? DefaultScript;
    public string Name => "mock";
    public bool IsOperational => true;
    public List<AiProviderRequest> Requests { get; } = [];

    public async Task<AiProviderResponse> CompleteAsync(AiProviderRequest request, CancellationToken cancel)
    {
        lock (Requests) Requests.Add(request);
        if (delay is { } d) await Task.Delay(d, cancel);
        return new AiProviderResponse("mock", "mock-deterministic-1", _script(request), request.UntrustedInputJson.Length / 4, 120);
    }

    /// <summary>One labelled fixture hazard and control, identical for identical input.</summary>
    public static string DefaultScript(AiProviderRequest request) => JsonSerializer.Serialize(new
    {
        schemaVersion = AiPrompt.SchemaVersion,
        outcome = "SUGGESTIONS",
        abstainReason = (string?)null,
        explanation = FixtureNotice + ".",
        missingInformation = new[] { "MOCK: describe the work method." },
        suggestions = new object[]
        {
            new { kind = "HAZARD", text = FixtureNotice + ": example hazard", forHazard = (string?)null, libraryId = (string?)null, rationale = "Deterministic test output.", confidence = "LOW" },
            new { kind = "CONTROL", text = FixtureNotice + ": example control", forHazard = FixtureNotice + ": example hazard", libraryId = (string?)null, rationale = "Deterministic test output.", confidence = "LOW" },
        },
    });
}

public static class AiProviderFactory
{
    /// <summary>
    /// Chooses the provider from configuration and fails closed: an unknown name is the disabled provider, the mock is refused in production, and named vendors without an
    /// adapter cannot answer. No vendor is contacted by anything built here.
    /// </summary>
    public static IAiProvider Create(AiOptions options, bool production) => (options.Provider ?? "disabled").Trim().ToLowerInvariant() switch
    {
        "mock" when !production => new MockAiProvider(),
        "openai" or "anthropic" or "gemini" or "selfhosted" => new NotImplementedAiProvider((options.Provider ?? "").Trim().ToLowerInvariant()),
        _ => new DisabledAiProvider(),
    };
}
