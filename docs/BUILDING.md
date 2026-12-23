# Building, testing, and publishing

## Prerequisites

- Windows 10 version 2004 (build 19041) or later, including Windows 11
- The [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0), which includes the .NET 10 Desktop Runtime needed to run Shackles. See also [Microsoft's Windows installation guide](https://learn.microsoft.com/en-us/dotnet/core/install/windows).

## Build and run

```powershell
.\build.ps1                        # Debug (the default)
.\build.ps1 -Configuration Release
.\build.ps1 all                    # Build both Debug and Release
dotnet run --project src\Shackles.App\Shackles.App.csproj
```

## Test

```powershell
.\build.ps1 -tests                 # Debug (the default)
.\build.ps1 Release -tests
.\build.ps1 all -tests             # Build and test both configurations
```

`-tests` (also `-Test`) runs the automated suite using the completed builds.
It includes unit tests, offscreen WPF component tests, and Windows integration
tests that exercise native APIs and child processes. Tests for unavailable
Windows features are reported as skipped. With `all`, both test runs finish
even if one fails, and any test failure makes the script fail.

The visible editor smoke test is opt-in:

```powershell
.\build.ps1 Release -InteractiveTests # Includes the automated suite and visible UI test
```

Or run the tests directly with `dotnet test`:

```powershell
# Everything except the visible UI test
dotnet test Shackles.slnx -c Release --filter "TestCategory!=Interactive"

# Only the native Windows integration tests
dotnet test Shackles.slnx -c Release --filter "TestCategory=WindowsIntegration&TestCategory!=Interactive"

# Everything except the Windows integration and visible UI tests
dotnet test Shackles.slnx -c Release --filter "TestCategory!=WindowsIntegration&TestCategory!=Interactive"
```

The last selection still includes offscreen component and client-library tests;
the whole test suite is broader than pure unit tests.

The app regression tests cover delayed operations, failed read-back after a successful
action, draft preservation, numeric precision, and field-specific validation. Cleanup
tests use injected failures to check retry and ownership without changing real policy.

## Publish

Create the normal x64 single-file package, which uses the separately installed
.NET 10 Desktop Runtime, with:

```powershell
.\build.ps1 -Publish
```

`-Publish` defaults to Release. The package is written to
`artifacts\publish\win-x64\Release` and contains `Shackles.exe`. Application
libraries and debug symbols are bundled into the executable, while the .NET
runtime is not included.

Use `.\build.ps1 Debug -Publish` for a Debug package or
`.\build.ps1 All -Publish` for both configurations. Each configuration has its own
folder under `artifacts\publish\win-x64`.

A self-contained build includes the .NET runtime, so it runs without a separate
runtime installation. Create one with:

```powershell
dotnet publish src\Shackles.App\Shackles.App.csproj `
  -c Release `
  -r win-x64 `
  --self-contained true `
  -p:PublishSingleFile=true `
  -o artifacts\Shackles-win-x64
```

## Optional WESP client

Shackles builds and publishes without the optional WESP client DLL. For local
WESP development, place an authorized x64 WESP 1.0 `espclient.dll` in
`local-dependencies\wesp` before building or publishing. That file is ignored
by Git and is copied beside the app only when present. See the
[local dependency instructions](../local-dependencies/wesp/README.md). A local SDK
copy does not establish public redistribution rights; follow the SDK's terms
before distributing it.

## App icon

`src\Shackles.App\Assets\Shackles.ico` contains every Windows app-icon size from
16 to 256 pixels. It is generated from the vector drawings in
`src\Shackles.App\Assets\Icon`: `48.xaml` is the main drawing, and `24.xaml` and
`16.xaml` are simplified versions that stay legible at small sizes. The app
header also displays `48.xaml` directly. After editing a drawing, regenerate the
icon with:

```powershell
dotnet run tools/render-icon.cs -- icon src/Shackles.App/Assets/Icon src/Shackles.App/Assets/Shackles.ico
```

To preview every size on light and dark backgrounds, render a sheet instead:

```powershell
dotnet run tools/render-icon.cs -- sheet artifacts/icon-preview.png src/Shackles.App/Assets/Icon
```
