using Xunit;

namespace WallLift.Tests;

/// <summary>
/// Tests that redirect APPDATA to a sandbox must not run alongside anything
/// that reads <c>SettingsStorage</c> or writes logs.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SandboxCollection
{
    public const string Name = "APPDATA-sandbox";
}
