using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Shackles.ExperimentalSandboxes.Interop;

namespace Shackles.ExperimentalSandboxes.Internal;

internal static class SandboxSupportProbe
{
    internal const uint CoreFeatureId = 61389575;
    internal const uint SpecificationFeatureId = 61155944;
    internal const uint RolloutFeatureId = 48433719;
    internal const ulong CreateCapability = 0x1;
    private const int ErrorNotSupported = 50;
    private const int ErrorInvalidParameter = 87;
    private const int ErrorCallNotImplemented = 120;
    private const int ENotImplemented = unchecked((int)0x80004001);
    private const uint BootFeatureConfiguration = 0;
    private const uint RuntimeFeatureConfiguration = 1;

    private static readonly (uint Id, string Name)[] KnownFeatureIds =
    [
        (CoreFeatureId, "BaseContainer core"),
        (SpecificationFeatureId, "BaseContainer sandbox specification"),
        (RolloutFeatureId, "UxAccOptimization")
    ];

    internal static ExperimentalSandboxSupport Probe() =>
        Probe(SandboxNativeApi.TryLoad, ReadKnownFeatureStates());

    internal static ExperimentalSandboxSupport Probe(
        SandboxNativeApiLoader load,
        ExperimentalFeatureState[] features)
    {
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(features);
        var osVersion = Environment.OSVersion.Version;
        var processModelVersion = ReadProcessModelVersion();
        if (!OperatingSystem.IsWindows())
        {
            return Create(
                ExperimentalSandboxAvailability.PlatformNotSupported,
                "Experimental process sandboxes are available only on Windows.",
                osVersion,
                processModelVersion,
                false,
                false,
                null,
                null,
                features);
        }

        if (!load(
                out var loaded,
                out var failure,
                out var libraryPresent,
                out var createExportPresent))
        {
            var availability = !libraryPresent
                ? ExperimentalSandboxAvailability.LibraryMissing
                : !createExportPresent
                    ? ExperimentalSandboxAvailability.EntryPointMissing
                    : ExperimentalSandboxAvailability.ProbeFailed;
            return Create(
                availability,
                failure ?? "The experimental sandbox API could not be loaded.",
                osVersion,
                processModelVersion,
                createExportPresent,
                false,
                null,
                null,
                features);
        }

        using var api = loaded!;
        return api.QueryExportPresent
            ? ProbeWithSupportQuery(api, osVersion, processModelVersion, features)
            : ProbeWithCreateCall(api, osVersion, processModelVersion, features);
    }

    private static ExperimentalSandboxSupport ProbeWithSupportQuery(
        ISandboxNativeApi api,
        Version osVersion,
        string? processModelVersion,
        ExperimentalFeatureState[] features)
    {
        if (!api.TryQuerySupport(out var capabilities, out var error))
        {
            return Create(
                ExperimentalSandboxAvailability.ProbeFailed,
                "Experimental_QuerySandboxSupport failed" +
                (error == 0 ? string.Empty : $" with {error} ({new Win32Exception(error).Message})") +
                ". The support query is authoritative, so Shackles keeps process " +
                "sandbox creation unavailable.",
                osVersion,
                processModelVersion,
                true,
                true,
                null,
                error == 0 ? null : error,
                features);
        }

        var available = (capabilities & CreateCapability) != 0;
        return Create(
            available
                ? ExperimentalSandboxAvailability.Available
                : ExperimentalSandboxAvailability.FeatureDisabled,
            available
                ? "Windows reports that Experimental_CreateProcessInSandbox is available."
                : BuildDisabledSummary(features, null),
            osVersion,
            processModelVersion,
            true,
            true,
            capabilities,
            null,
            features);
    }

    private static ExperimentalSandboxSupport ProbeWithCreateCall(
        ISandboxNativeApi api,
        Version osVersion,
        string? processModelVersion,
        ExperimentalFeatureState[] features)
    {
        if (api.TryCreateProcess(
                null,
                null,
                null,
                null,
                ProcessCreationFlags.None,
                0,
                out var processInformation,
                out var error))
        {
            return Create(
                ExperimentalSandboxAvailability.ProbeFailed,
                $"Experimental_CreateProcessInSandbox unexpectedly created PID " +
                $"{processInformation.ProcessId} for a probe without a command line. " +
                TerminateUnexpectedProbeProcess(processInformation) +
                " Shackles cannot confirm the launch contract on this build.",
                osVersion,
                processModelVersion,
                true,
                false,
                null,
                null,
                features);
        }

        if (IsUnsupportedError(error))
        {
            return Create(
                ExperimentalSandboxAvailability.FeatureDisabled,
                BuildDisabledSummary(features, error),
                osVersion,
                processModelVersion,
                true,
                false,
                null,
                error,
                features);
        }

        if (error == ErrorInvalidParameter)
        {
            return Create(
                ExperimentalSandboxAvailability.Available,
                "This build has no Experimental_QuerySandboxSupport export. The create " +
                "API reached normal argument validation, so the experimental sandbox " +
                "feature appears enabled.",
                osVersion,
                processModelVersion,
                true,
                false,
                null,
                error,
                features);
        }

        return Create(
            ExperimentalSandboxAvailability.ProbeFailed,
            "This build has no Experimental_QuerySandboxSupport export, and the create " +
            "API rejected the safe probe " +
            (error == 0
                ? "without reporting an error."
                : $"with {error} ({new Win32Exception(error).Message}).") +
            " Shackles cannot confirm that process sandbox creation is available.",
            osVersion,
            processModelVersion,
            true,
            false,
            null,
            error == 0 ? null : error,
            features);
    }

    private static ExperimentalSandboxSupport Create(
        ExperimentalSandboxAvailability availability,
        string summary,
        Version osVersion,
        string? processModelVersion,
        bool createExportPresent,
        bool queryExportPresent,
        ulong? capabilityMask,
        int? probeErrorCode,
        IReadOnlyList<ExperimentalFeatureState> features) =>
        new(
            availability,
            summary,
            osVersion,
            processModelVersion,
            createExportPresent,
            queryExportPresent,
            capabilityMask,
            probeErrorCode,
            features);

    internal static bool IsUnsupportedError(int error) =>
        error is ErrorNotSupported or ErrorCallNotImplemented or ENotImplemented;

    internal static string BuildDisabledSummary(
        IReadOnlyList<ExperimentalFeatureState> features,
        int? error)
    {
        var detail = error.HasValue
            ? $"Windows returned {error.Value} ({new Win32Exception(error.Value).Message}). "
            : string.Empty;
        var states = string.Join(
            ", ",
            features.Select(feature =>
                $"{feature.Id} ({FormatConfigurationState(feature.ConfigurationState)})"));
        var state = features.Count == 0
            ? "Feature Store state is unavailable."
            : features.All(feature =>
                feature.ConfigurationState == ExperimentalFeatureConfigurationState.Enabled)
                ? $"Every Feature Store gate Shackles checks is enabled: {states}. " +
                  "Windows may depend on other gates that Shackles does not read."
                : $"Feature Store gates Shackles checks: {states}. " +
                  "These are only the known gates; Windows may depend on others.";
        return detail +
               "processmodel.dll exports Experimental_CreateProcessInSandbox, but " +
               "Windows does not make process sandbox creation available on this " +
               "installation. " +
               state;
    }

    private static string FormatConfigurationState(
        ExperimentalFeatureConfigurationState state) =>
        state switch
        {
            ExperimentalFeatureConfigurationState.Enabled => "enabled",
            ExperimentalFeatureConfigurationState.Disabled => "disabled",
            ExperimentalFeatureConfigurationState.Default => "default",
            _ => "unknown"
        };

    internal static ExperimentalFeatureState[] ReadKnownFeatureStates()
    {
        if (!OperatingSystem.IsWindows())
        {
            return KnownFeatureIds
                .Select(feature => new ExperimentalFeatureState(
                    feature.Id,
                    feature.Name,
                    ExperimentalFeatureConfigurationState.Unknown,
                    null))
                .ToArray();
        }

        return KnownFeatureIds
            .Select(feature => ReadFeatureState(feature.Id, feature.Name))
            .ToArray();
    }

    private static ExperimentalFeatureState ReadFeatureState(
        uint id,
        string name)
    {
        var configuration = TryReadFeatureConfiguration(
            id,
            RuntimeFeatureConfiguration) ??
            TryReadFeatureConfiguration(id, BootFeatureConfiguration);
        return configuration.HasValue
            ? new ExperimentalFeatureState(
                id,
                name,
                DecodeFeatureConfigurationState(
                    configuration.Value.CompactState),
                configuration.Value.CompactState & 0xF)
            : new ExperimentalFeatureState(
                id,
                name,
                ExperimentalFeatureConfigurationState.Unknown,
                null);
    }

    private static NativeFeatureConfiguration? TryReadFeatureConfiguration(
        uint id,
        uint configurationType)
    {
        try
        {
            ulong changeStamp = 0;
            return NativeMethods.RtlQueryFeatureConfiguration(
                    id,
                    configurationType,
                    ref changeStamp,
                    out var configuration) == 0
                ? configuration
                : null;
        }
        catch (Exception exception) when (
            exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    internal static ExperimentalFeatureConfigurationState
        DecodeFeatureConfigurationState(uint compactState) =>
        ((compactState >> 4) & 0x3) switch
        {
            0 => ExperimentalFeatureConfigurationState.Default,
            1 => ExperimentalFeatureConfigurationState.Disabled,
            2 => ExperimentalFeatureConfigurationState.Enabled,
            _ => ExperimentalFeatureConfigurationState.Unknown
        };

    private static string? ReadProcessModelVersion()
    {
        try
        {
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "processmodel.dll");
            return File.Exists(path)
                ? FileVersionInfo.GetVersionInfo(path).FileVersion
                : null;
        }
        catch
        {
            return null;
        }
    }

    private static string TerminateUnexpectedProbeProcess(
        NativeProcessInformation processInformation)
    {
        // Zero and the -1 current-process pseudo handle must never be terminated or closed.
        using var thread = processInformation.Thread is 0 or -1
            ? null
            : new SafeThreadHandle(processInformation.Thread);
        if (processInformation.Process is 0 or -1)
        {
            return "Windows did not return a process handle to terminate.";
        }

        using var process = new SafeProcessHandle(processInformation.Process);
        if (NativeMethods.TerminateProcess(process, 1) != 0)
        {
            return "Shackles terminated it.";
        }

        var error = Marshal.GetLastPInvokeError();
        return $"Shackles could not terminate it: {new Win32Exception(error).Message}";
    }
}
