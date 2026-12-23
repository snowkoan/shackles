# Shackles

<img width="2465" height="1565" alt="image" src="https://github.com/user-attachments/assets/51912f2e-0ec1-4e0a-85f2-c745adbb55d1" />

Shackles is a Windows desktop app for applying and inspecting Windows process restrictions.

Windows has several built-in ways to rein in a program. It can cap the program's CPU and memory use, cut off its network access, or keep it away from certain files. Each of these mechanisms works differently and has its own rules. Shackles gives each one its own workspace, so you can try it on a real program and see what it applies to, how long it lasts, and what it changes on your computer.

Shackles is a workbench for exploring these mechanisms, not a finished security product. Some of them are experimental or only partly documented by Microsoft. Shackles includes them anyway: it checks whether your version of Windows supports each one, labels experimental features clearly, and reports what Windows actually did.

## Workspaces

| Workspace | What it does | Works with |
| --- | --- | --- |
| [**Job Objects**](docs/JOB-OBJECTS.md) | Puts limits on CPU, memory, process count, network bandwidth, and more for a group of programs, and shows their live usage. | New or running programs |
| [**App Containers**](docs/APP-CONTAINERS.md) | Runs a program in an AppContainer, a Windows sandbox with its own identity. You choose which files, registry keys, and capabilities (such as network access) it gets. | New programs |
| [**Experimental Sandboxes**](docs/EXPERIMENTAL-SANDBOXES.md) | Starts a program in a sandbox using a new, experimental Windows API. Windows itself enforces the file, network, and UI rules. | New programs |
| [**WESP Blocking**](docs/WESP-BLOCKING.md) (preview) | Blocks a program from chosen folders and registry keys (or makes them read-only for it) and from starting chosen programs, using the preview Windows Endpoint Security Platform (WESP). | New or running programs |
| [**WFP Blocking**](docs/WFP-BLOCKING.md) | Blocks a program's network traffic using the Windows Filtering Platform (WFP), the engine behind Windows Firewall. | Every run of a program, matched by its full path |

Each workspace name links to a detailed guide.

## Good to know

- **Some restrictions can only be set at launch.** App Containers and Experimental Sandboxes must start the program themselves. Job Objects and WESP Blocking can also take a program that's already running, but not the child programs it has already started.
- **Joining a job is permanent.** Windows has no way to remove a process from a Job Object. Once a program is in a job, it stays there until it exits.
- **Some workspaces need administrator rights.** WESP Blocking and WFP Blocking only work when Shackles runs as administrator. If it doesn't, they offer to open an administrator copy.
- **Most changes are temporary.** Network rules, WESP rules, and AppContainer profiles and permissions are removed when you close their tab or session, or exit Shackles. A job's limits stay in place until its processes exit. If cleanup fails, Shackles tells you and lets you retry.
- **Use a test machine for experimental and preview features.** WESP needs a preview driver, and the experimental Brokered File System (BFS) option in App Containers can freeze Windows 11 version 25H2. Shackles is a research tool: don't rely on it to contain hostile software.

## Getting started

Shackles runs on Windows 10 version 2004 (build 19041) or later, including Windows 11.

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).
2. Build and start Shackles from the repository folder:

   ```powershell
   .\build.ps1
   dotnet run --project src\Shackles.App\Shackles.App.csproj
   ```

To run the automated tests, use `.\build.ps1 -tests`.

To package Shackles as a single `Shackles.exe`, run `.\build.ps1 -Publish`; the result is in `artifacts\publish\win-x64\Release`. That file needs the **.NET 10 Desktop Runtime** on the computer where it runs. The base .NET Runtime and ASP.NET Core Runtime don't include the desktop components, so they won't work. To check, run `dotnet --list-runtimes` and look for `Microsoft.WindowsDesktop.App 10.x`.

[Building, testing, and publishing](docs/BUILDING.md) covers more options, including a self-contained build that doesn't need .NET installed.

### WESP (optional)

Shackles builds and runs without WESP; the WESP Blocking workspace explains what's missing. To use it, you need a test machine with the preview WESP driver installed and an authorized `espclient.dll` from the WESP preview package. Put the DLL in `local-dependencies\wesp` and rebuild, as described in the [local dependency instructions](local-dependencies/wesp/README.md).

> [!WARNING]
> Read the [WESP setup guide](docs/WESP-BLOCKING.md#setting-up-wesp-10) before installing or upgrading the WESP driver. Rules left over from an older driver can crash Windows after an upgrade.

## Security

- Shackles asks Windows only for the access each action needs.
- Before changing a running process, it checks that the process ID still belongs to the same program, to avoid acting on a different program that has reused the ID.
- It starts programs directly, never through a command shell, and refuses batch files (`.bat`, `.cmd`), which Windows would run through `cmd.exe` with different quoting rules.
- It records AppContainer profile and permission changes before making them, so it can undo them after a crash.
- It only reads experimental Windows feature settings; it never changes them.
- WESP Blocking starts programs with your normal (non-administrator) rights unless you choose **Launch elevated**.
- WFP Blocking adds only block rules, in a temporary session that Windows removes if Shackles exits unexpectedly.
- Shackles contains no passwords, keys, or certificates.

## Related tools

- [Process Governor](https://github.com/lowleveldesign/process-governor) sets common CPU, memory, affinity, time, and priority limits from the command line.
- [System Informer](https://github.com/winsiderss/systeminformer) and [Process Explorer](https://learn.microsoft.com/en-us/sysinternals/downloads/process-explorer) are strong process inspectors.
- [Microsoft Execution Containers (MXC)](https://github.com/microsoft/mxc) runs programs under a policy, with fallbacks for different Windows versions. It's a useful reference for AppContainer, BFS, and sandbox compatibility.

Shackles focuses instead on an interactive view of each mechanism, showing both what you asked for and what Windows actually applied.
