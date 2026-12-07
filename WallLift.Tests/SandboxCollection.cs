using Xunit;

namespace WallLift.Tests;

/// <summary>
/// Tests that redirect APPDATA to a sandbox must not run alongside anything
/// that reads <c>SettingsStorage</c> or writes logs. The same applies to tests
/// that switch the process-wide UI language, so they share this collection.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SandboxCollection
{
    public const string Name = "APPDATA-sandbox";
}

/// <summary>
/// Process-wide <see cref="LocalizationService"/> language must not change
/// while another suite reads it.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LocalizationCollection
{
    public const string Name = "Localization";
}

/// <summary>
/// TST-09: tests that mutate process-wide single-instance state (pipe name
/// override, <c>ReadTimeout</c>) must not run alongside anything else — a
/// concurrent suite could listen on, or connect to, the same pipe.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SingleInstanceCollection
{
    public const string Name = "SingleInstance";
}
