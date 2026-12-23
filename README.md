# Shackles

<img width="2465" height="1565" alt="image" src="https://github.com/user-attachments/assets/51912f2e-0ec1-4e0a-85f2-c745adbb55d1" />

Shackles is a Windows desktop app for applying and inspecting Windows process restrictions. Each Windows mechanism has its own workspace, with its scope, lifetime, and host effects shown explicitly.

It is intentionally an exploration workbench, not only a polished wrapper around stable public APIs. If Windows provides an observable restriction mechanism, Shackles may expose it even when the contract is experimental, build-dependent, partially documented, or still evolving. Such mechanisms belong in the normal build when practical; Shackles discovers availability at runtime, labels support and risk explicitly, and reports what the operating system actually accepts or rejects.

## Workspaces

| Workspace | Process model | Controls | Lifetime and host effects |
| --- | --- | --- | --- |
| **Job Objects** | Attach or launch | Job limits and telemetry | Session-owned kernel object; assignment cannot be undone |
| **App Containers** | Launch only | AppContainer/LPAC identity, capabilities, and resource grants | Reusable profile/SID; file access through temporary ACLs or experimental BFS; registry access through ACLs |
| **Experimental Sandboxes** | Launch only | Experimental identity, path, network, and UI policy | Dynamically probed; no host ACL changes |
| **WESP Blocking (preview)** | Attach, or launch as the signed-in user (elevated only on request) | Block or make read-only selected folders and registry keys; optionally block UNC paths; block selected child executable names | Client-session rules scoped by process context; no persistent permission changes |
| **WFP Blocking** | Full-path application identity | Block inbound/outbound ALE authorization; optionally scope by user, IP/CIDR, protocol, port, or interface | Dynamic BFE session; explicit normal cleanup and automatic crash cleanup |

The workspaces are not interchangeable. Job Objects and WESP Blocking can accept
running processes, while identity and sandbox policy must be applied at launch.
Job Objects and WESP Blocking use the same searchable, refreshable running-process
picker; each workspace then presents its own confirmation and result semantics.
Applying WESP Blocking to a running process affects its later operations and
children it starts afterward; it cannot undo earlier operations or tag descendants
that are already running. WFP Blocking is different again: it does not attach to
a PID or launch a target, but applies to every execution Windows classifies with
the configured full-path application identity. Experimental status is
descriptive rather than
exclusionary: it changes the warnings, evidence, and availability checks, not
whether a mechanism is considered worth exploring.

> [!IMPORTANT]
> Windows does not provide a Job Object detach operation. Once a process is assigned successfully, it remains in that job for the rest of the process lifetime. Shackles validates each PID immediately before assignment and reports success or failure separately for every process.

## Runtime requirement

> [!IMPORTANT]
> The normal, framework-dependent build requires the **.NET 10 Desktop Runtime**. Install it from Microsoft's [official .NET 10 download page](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) before running Shackles. The base **.NET Runtime** and **ASP.NET Core Runtime** do not include WPF and are not sufficient.

- [Download .NET 10 from Microsoft](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
  - To run Shackles, choose **.NET Desktop Runtime 10** for the machine architecture (normally x64).
  - To build Shackles, install the **.NET 10 SDK** instead; the SDK includes the desktop runtime.
- [Microsoft's Windows installation guide](https://learn.microsoft.com/en-us/dotnet/core/install/windows)

You can verify the desktop runtime with:

```powershell
dotnet --list-runtimes
```

Look for `Microsoft.WindowsDesktop.App 10.x` in the output.

Shackles can also be published as a self-contained executable. A self-contained build includes the required .NET runtime and does not require a separate runtime installation.

## Build and run

Prerequisites:

- Windows 10 version 2004 (build 19041) or later, including Windows 11
- [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)

```powershell
.\build.ps1
.\build.ps1 -Configuration Release
.\build.ps1 all # Build both Debug and Release
dotnet run --project src\Shackles.App\Shackles.App.csproj
```

Build and run the tests with:

```powershell
.\build.ps1 -tests # Debug (the default)
.\build.ps1 Release -tests
.\build.ps1 all -tests # Build and test both configurations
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

Or run the tests directly with:

```powershell
dotnet test Shackles.slnx -c Release --filter "TestCategory!=Interactive"
```

Run only native Windows integration tests with:

```powershell
dotnet test Shackles.slnx -c Release --filter "TestCategory=WindowsIntegration&TestCategory!=Interactive"
```

Run the tests outside the Windows integration and interactive categories with:

```powershell
dotnet test Shackles.slnx -c Release --filter "TestCategory!=WindowsIntegration&TestCategory!=Interactive"
```

This last selection still includes offscreen component and client-library tests;
the whole test suite is broader than pure unit tests.

The app regression tests cover delayed operations, failed read-back after a successful
action, draft preservation, numeric precision, and field-specific validation. Cleanup
tests use injected failures to check retry and ownership without changing real policy.

Create the normal x64 single-file package, which uses the separately installed
.NET 10 Desktop Runtime, with:

```powershell
.\build.ps1 -Publish
```

`-Publish` defaults to Release. The package is written to
`artifacts\publish\win-x64\Release` and contains `Shackles.exe`. Application
libraries and debug symbols are bundled into the executable, while the .NET
runtime is not included.

Shackles builds and publishes without the optional WESP client DLL. For local
WESP development, place an authorized x64 WESP 1.0 `espclient.dll` in
`local-dependencies\wesp` before building or publishing. That file is ignored
by Git and is copied beside the app only when present. See the
[local dependency instructions](local-dependencies/wesp/README.md). A local SDK
copy does not establish public redistribution rights; follow the SDK's terms
before distributing it.

Use `.\build.ps1 Debug -Publish` for a Debug package or
`.\build.ps1 All -Publish` for both configurations. Each configuration has its own
folder under `artifacts\publish\win-x64`.

Create a self-contained x64 build with:

```powershell
dotnet publish src\Shackles.App\Shackles.App.csproj `
  -c Release `
  -r win-x64 `
  --self-contained true `
  -p:PublishSingleFile=true `
  -o artifacts\Shackles-win-x64
```

## WESP Blocking preview workspace

The **Windows Endpoint Security Platform (WESP)** is a preview Windows
enforcement framework. Shackles uses it as a deliberately small, default-allow
blocking proof of concept: a launched root starts with the signed-in user's
standard (non-elevated) token, a selected running program keeps the token it
already has, and configured WESP rules subtract selected file, registry, and
child-process operations. This is **WESP Blocking**, not a general sandbox.

See the [WESP Blocking design and usage guide](docs/WESP-BLOCKING.md) for the
complete rule semantics, lifecycle, compatibility strategy, troubleshooting,
and known boundaries.

### Requirements

- An x64 Windows test image supported by the supplied WESP preview 1.0.0 package.
- The matching WESP 1.0 `wesp` driver installed and running, with Windows
  test-signing enabled for the current boot when required by that package.
- Shackles started with **Run as administrator**. Connecting to WESP requires a
  high-integrity process token.
- No other Shackles instance with an active WESP Blocking session.

The WESP client is optional and supplied locally. Shackles checks
`SHACKLES_WESP_CLIENT_DLL` first, then `espclient.dll` beside the application,
then `%SystemRoot%\System32\espclient.dll`. It does not load from the source
checkout's `local-dependencies` directory at runtime. The support status checks
that the selected DLL loads and exposes the baseline client APIs. Driver
connectivity and the capabilities needed by the configured policy are exercised
on first launch; if registration or connection fails, Shackles also reports the
observed `wesp` service state.

Before upgrading a WESP driver, use a clean test machine or unregister **all WESP
clients**. WESP 1.0 does not support upgrading persisted rules, and old rules can
cause a bugcheck with a newer driver. Shackles' startup cleanup runs after boot
and cannot replace that pre-upgrade step. The
[setup guidance](docs/WESP-BLOCKING.md#setting-up-wesp-10) also covers the separate
Windows Insider Beta enablement route and retail code-integrity requirements.

### Basic usage

1. Open the **WESP Blocking** tab and wait for the client support check. If the
   DLL is missing, the page shows setup instructions before elevation. Supply
   an authorized x64 WESP 1.0 `espclient.dll` beside the running app and select
   **Refresh support**, or follow the local dependency instructions and rebuild.
   Once the client is available, **Open WESP Blocking as administrator** opens
   a separate elevated copy if needed. Policy controls require high integrity.
2. On **Files**, add existing folders as **Blocked** or **Read-only**. Optionally
   select **Block access to UNC paths** to cover network paths such as
   `\\server\share`.
3. On **Registry**, add a key as **Blocked** or **Read-only**. The key need not
   exist yet; HKCU, HKLM, HKCR, HKU, and canonical `\REGISTRY\MACHINE` or
   `\REGISTRY\USER` paths are accepted. HKCU and HKCR follow the account running
   Shackles; Shackles warns when that is not the desktop user.
4. On **Child applications**, enter an executable name such as `powershell.exe`,
   or browse or paste a full path as a convenience. The file does not need to
   exist; Shackles keeps only its final name. Matching is case-insensitive but
   otherwise exact, including the extension and regardless of folder.
5. To launch a new root, choose its executable, optional arguments, and optional
   working directory, then select **Start WESP Blocking and launch**. The root is
   created suspended and runs only after WESP has tagged it. Batch scripts must be
   started through `cmd.exe /c`. **Launch elevated (inherits Shackles'
   administrator token)** is off by default; see
   [Root launch token](#root-launch-token) below.
6. To use a process that is already running, select **Start WESP Blocking with
   running processes…**, then search or refresh the shared running-process picker
   also used by Job Objects and select one or more processes. The root executable
   is optional for this path. While a session is active, use **Apply to running
   processes…** to add more.
7. Inspect **Processes using this session** and **Session activity**. The activity
   feed includes the process and observed target for blocked file and registry
   operations and records selected processes plus newly created root and child
   processes. Child-launch rows name the process that started the child and show
   the child (**Blocked child** or **Child process**) on the target line. If WESP
   does not report that process, the row names only the child. Use **Save
   logs…** to export the retained feed as a UTF-8 tab-separated file.
   Select **Close blocking session** when finished. Selected existing processes
   remain running; Shackles requests termination only of roots it launched.

| Rule | Effect in the tagged process tree |
| --- | --- |
| Blocked folder | Denies the configured blockable reads, opens, mappings, changes, enumeration, and named-stream access on the folder and descendants. |
| Read-only folder | Allows ordinary reads; denies creation, replacement, truncation, write-capable opens, later writes, writable mappings, deletes, renames, and other configured changes. |
| Block UNC paths | Applies blocked-folder behavior to MUP-backed UNC paths and descendants. |
| Blocked registry key | Denies the configured reads and mutations on the key and descendants, and renaming any ancestor key up to the hive key. |
| Read-only registry key | Allows supported queries/enumeration while denying create/open-for-write, configured mutations, and ancestor-key renames. |
| Blocked child application | Denies child creation when the image's final executable name matches, regardless of path. |

A user hive root or its `Software` key also covers that user's separate
`<SID>_Classes` hive. Folder paths may use drive-letter, UNC, `\\?\`, or `\??\`
forms; device (`\\.\`), volume GUID, and `GLOBALROOT` paths are rejected because
rules written that way would never match.

### Root launch token

Shackles must be elevated to connect to WESP, but rules match the session's
process context, not the target's token. By default an elevated Shackles
therefore starts the root as a child of the signed-in user's desktop shell, so
the root receives the shell's standard token while Shackles still creates it
suspended and tags it. Shackles first confirms that the shell runs as the same
account and is not elevated; if no such shell exists (for example, Explorer is
not running, User Account Control is off, the built-in Administrator is signed
in, or Shackles was elevated with another account), the launch fails with an
explanation.

Selecting **Launch elevated** instead gives the root Shackles' administrator
token. Outside the configured rules it can then change machine-wide locations
such as HKLM and Program Files, and it can end Shackles, which disconnects the
WESP client and removes every rule in the session. The launch notice and
activity row state which token the root received.

### Design and lifecycle summary

Before installing a policy, Shackles removes its prior stable client registration,
connects a fresh client, and explicitly clears all rules for that client. If WESP
cannot confirm a clean starting state—including when another Shackles client is
still connected—startup stops before new rules are installed.

Shackles can then create a root suspended and resume it only after attaching a
per-session value under its private process context key. For a selected running
process, it verifies the PID and creation time against the process object returned
by WESP before attaching the same value. `PROCESS_CREATE` rules propagate that
value to children started afterward; if WESP cannot establish the tag on a new
child, that child launch is blocked. Already-running descendants are not tagged.
The design uses no broker, Job Object, or target ACL changes.

Block enforcement is synchronous. **Session activity** records root launches and
selected running processes directly, and receives blocked operations and
successful child creation through asynchronous, best-effort WESP notifications.
With a validated notification layout, each blocked entry identifies both the
observed target and the configured rule that matched. The capture status keeps
session-wide counts of dropped, undecodable, and unmatched notifications and of
notification buffers that stopped. The retained feed can be saved after the
session closes as a UTF-8 tab-separated log with session and policy context;
fields that a spreadsheet would treat as formulas are prefixed with an
apostrophe, and an existing file is replaced only after the new log is written.

Shackles loads the WESP client DLL once per process. If **Refresh support**
selects a different copy afterward, it asks for a restart instead of mixing two
copies.

Closing first requests termination of roots launched by Shackles, then removes
the rules, disconnects, and unregisters the client. Processes selected while
already running are never terminated by session close. Selected processes and
descendants may therefore continue unrestricted after rule removal. If a
launched root remains, or live callback state cannot safely be released,
Shackles retains the session for retry and shows **CLEANUP NEEDED**; selected
processes stay listed because the rules still apply to them. Other close errors
are still reported even if the session has closed.

WESP layouts may change. Shackles displays the connected client version but does
not reject it solely by version. It checks required exports, event capabilities,
and built-in properties, while context-key support is validated by the actual
filter, rule, and tagging operations. The current managed ABI layout profile
targets the supplied x64 WESP preview 1.0.0 client and headers. For an
unvalidated DLL version, enforcement can continue but extended process details
in asynchronous activity rows are left unknown until that notification layout
is validated.

> [!WARNING]
> Treat this as WESP enforcement research, not an adversarial security boundary.
> Existing untagged or single-instance processes, inherited handles, brokered
> work, path aliases, pre-existing mappings, and WESP events absent from the
> tested preview remain outside the current claim.

## WFP Blocking workspace

WFP Blocking installs ordinary block filters through the documented Windows
Filtering Platform management API. Shackles remains a user-mode policy client;
Windows enforces the rules at its stateful Application Layer Enforcement (ALE)
authorization layers. The workspace does not install a driver, launch or attach
to a process, or change target permissions.

See the [WFP Blocking design and usage guide](docs/WFP-BLOCKING.md) for the full
identity, matching, direction, lifecycle, and future-extension model.

The executable selector requires an existing, fully qualified path. Windows
derives `FWPM_CONDITION_ALE_APP_ID` from that path, so this is not basename,
hash, signer, or PID matching. A rule can cover inbound, outbound, or both across
IPv4 and/or IPv6, then optionally narrow the block by the current user's ALE
identity, local or remote address/CIDR, TCP/UDP or best-effort ICMP, one exact
local or remote port, and one local interface LUID. All selected scopes must
match.

IPv4-only rules include a V6 ALE companion constrained to IPv4-mapped addresses,
covering true dual-stack sockets that Windows may not classify at the V4 layer.

Inbound and outbound describe how an ALE flow is initiated. Outbound rules
authorize TCP connects and first outbound datagrams; inbound rules authorize TCP
accepts and first inbound datagrams. Replies remain part of an authorized flow,
and Windows may reauthorize flows after a policy change. The current workspace
does not separately prevent bind, listen, or raw-socket creation.

> [!IMPORTANT]
> Changing WFP policy requires **Run as administrator**. An unelevated workspace
> stays locked and offers **Open WFP Blocking as administrator**, opening a
> separate elevated copy directly on that workspace.

WFP can create persistent filters, but Shackles intentionally uses a dynamic BFE
session. Normal close transactionally removes every filter, then the private
sublayer and provider. If Shackles exits unexpectedly, BFE removes the same
dynamic objects when its RPC session ends. Session, rule, and filter GUIDs appear
in display names; provider data carries the Shackles marker plus session and
rule IDs. That makes live policy attributable and supports later enumeration
without relying on a friendly filename.

## App Containers workspace

Each sandbox creates a unique profile and SID on its first successful launch and reuses that identity later. The workspace supports AppContainer or LPAC isolation, child and environment policy, network and resource capabilities, `enterpriseAuthentication`, additional capability names entered one per line, and explicit file or registry grants. Windows derives a capability SID from any name, so a misspelled capability name is accepted but grants nothing. Batch scripts (`.bat` and `.cmd`) cannot be launched directly because Windows runs them through `cmd.exe`, which parses arguments differently from other programs.

File access has two explicit backends:

- **Host ACL grants** add a temporary allow ACE for the sandbox SID.
- **Brokered File System (BFS)** asks Windows to broker selected paths without changing their ACLs.

Registry grants always use temporary ACL entries. A registry grant covers the selected key and its subkeys, including existing ones; a whole hive such as `HKCU` cannot be granted. Keys are checked when added and can be entered with full or abbreviated root names or pasted from Registry Editor's address bar. Shackles refuses to grant access to an object that has no ACL (a NULL DACL), because everyone already has full access to it. Drafts do not change host state. Shackles journals cleanup intent before creating the profile or applying ACL or BFS policy, releases resource policy when the final directly tracked process exits or a launch fails, and reapplies it for a later launch. A granted file, folder, or key that has since been deleted has nothing left to revoke and does not block cleanup. Closing the tab or app also terminates directly tracked processes and deletes the generated profile. Incomplete cleanup keeps a **CLEANUP NEEDED** tab with **Retry cleanup**; the next run also attempts journal recovery. Support checks and recovery start in the background when the workspace first opens.

### Brokered File System (experimental)

BFS is intended to give an agent-style AppContainer access to selected existing host paths without rewriting each target's DACL. In BFS mode, Shackles adds the `AgenticAppContainer` capability checked by `bfs.sys` to the launched process token, then uses `bfscfg.exe` to associate path rules with the generated AppContainer profile. The capability makes the token eligible for brokering; the per-profile path rules grant the actual access. Neither step adds an ACE to the target.

Shackles discovers BFS at runtime, resolves the OS-shipped `%SystemRoot%\System32\bfscfg.exe` by absolute path, reports whether `bfs.sys` is present, and never falls back silently to ACL mutation. Read/run rules are brokered read-only, read/write/delete rules are brokered read/write, directory rules include descendants, and policy is cleared by AppContainer profile name. The one exception follows MXC: a rule for the root of the Windows system drive (normally `C:\`) is added without inheritance, so it does not extend to the rest of the drive.

> [!WARNING]
> BFS and `bfscfg.exe` are observable Windows components, but their policy contract is experimental and partially documented. Tool presence means only that Shackles can attempt the operation. [Microsoft MXC currently compiles its BFS tier out](https://github.com/microsoft/mxc/blob/main/docs/process-container/os-version-support.md) because `bfscfg.exe` can deadlock Windows 11 25H2. Shackles requires explicit confirmation, waits at most ten seconds for each tool invocation, journals uncertain policy, and retains the profile when clearing fails. A kernel-side stall can outlive that timeout; use a disposable test machine.

The command mapping and lifecycle follow [MXC's `FileSystemBfsManager`](https://github.com/microsoft/mxc/blob/main/src/backends/appcontainer/common/src/filesystem_bfs.rs); the required token capability follows [MXC's AppContainer launcher](https://github.com/microsoft/mxc/blob/main/src/backends/appcontainer/common/src/appcontainer_runner.rs). Automated tests use an injected configurator and do not execute `bfscfg.exe`.

This direct AppContainer + `bfscfg.exe` mode is separate from the **Experimental Sandboxes** workspace. That workspace submits native path rules through the probed SBOX/processmodel contract and leaves their implementation and lifetime to Windows; Shackles does not run `bfscfg.exe` for those launches.

Network connectivity and `enterpriseAuthentication` are separate; SMB access still depends on normal share, filesystem, firewall, and domain policy. Children remain in the boundary, but Shackles tracks only directly launched roots.

## Experimental process sandboxes workspace

This launch-only workspace calls `Experimental_CreateProcessInSandbox` directly, with no MXC or AppContainer fallback. Shackles probes the exports and `Experimental_QuerySandboxSupport` at runtime, disabling **New sandbox** unless Windows advertises process creation. When the query export exists, its answer is final; if the query itself fails, support is reported as undetermined. Only builds without the query export fall back to a create call with no command line or policy, which enables launches only if Windows reaches argument validation (`ERROR_INVALID_PARAMETER`). Any other result keeps **New sandbox** disabled, and a process the fallback probe unexpectedly creates is terminated.

The current policy covers optional AppContainer/LPAC identity, integrity, Win32k and UI limits, native filesystem rules, network/proxy capabilities, and environment handling. Native path rules do not change host ACLs. Each directory can appear in a sandbox's policy only once. The optional read-only access to the target's directory and read/write access to an explicit working directory apply to that launch only; they are not added to the tab's policy and never override a policy rule for the same directory. Deny rules and proxy mode are rejected before launch when Windows does not advertise them (support bits `0x2` and `0x4`). If Windows rejects the clean environment block, the launch fails rather than silently inheriting Shackles' environment. Batch scripts (`.bat`, `.cmd`) are rejected; launch `cmd.exe /c` explicitly instead. Each launch receives a separate OS-managed job whose handle the API does not expose.

> [!WARNING]
> This API is experimental and build-dependent. The support query is authoritative; Shackles never writes feature overrides or fabricates support.

That experimental status is the reason the workspace probes and explains the mechanism, not a reason to compile it out. The same principle applies to other OS-shipped restriction facilities that Shackles may add: include the exploration surface when practical, detect it at runtime, and keep unsupported actions unavailable without disguising why.

### Enablement research

On Windows 11 25H2 build `26200.9106`, `processmodel.dll` exported both APIs but the support mask was `0`; MXC 0.8 selected its `appcontainer-dacl` fallback. Public symbols showed this effective feature chain:

| Feature ID | Symbolic name | Observed state |
| --- | --- | --- |
| `61155944` | `ProjectTessera_CreateProcessInSandbox` | Enabled by user override |
| `61389575` | `Tessera_202605Retail` | Enabled by user override |
| `48433719` | `UxAccOptimization` | Disabled at image default |

Forcing only the final gate in a disposable debugger process changed the mask from `0` to `1`, confirming the immediate cause without changing the host.

Shackles reads these three gates (read-only) and lists their states in the workspace's support details. They are only the gates known so far: Windows can depend on others, so all three being enabled does not guarantee support.

For research machines, the corresponding unsupported ViVeTool experiment is:

```powershell
ViVeTool.exe /enable /id:61155944,61389575,48433719
```

This is research only, not a Shackles setup step. `48433719` is a broad rollout dependency, overrides may be ignored, and internal IDs can change. Prefer a disposable Insider/Experimental build `26600+`, as described in the [MXC support matrix](https://github.com/microsoft/mxc/blob/main/docs/process-container/os-version-support.md), then verify after reboot:

```powershell
wxc-exec.exe --probe
```

MXC should report `"tier": "base-container"`, and Shackles should show support bit `0x1`. Do not patch `processmodel.dll` or weaken Secure Boot/Test Signing to force the API.

## What the current Job Objects workspace manages

Shackles uses the documented Win32 Job Object APIs. The current workspace groups its configuration surface by intent rather than exposing an unsafe raw-structure editor:

- hard limits for process count, user time, working set, committed memory, priority, scheduling, affinity, lifetime, and child-process behavior;
- CPU rate modes: rate, hard cap, relative weight, and minimum/maximum rate, entered as percentages with up to two decimal places because Windows stores them in hundredths of a percent;
- outbound network bandwidth and DSCP policy where the operating system supports it;
- USER and clipboard restrictions;
- notification-only thresholds, kept visually separate from enforced limits;
- processor-group affinity and end-of-job behavior;
- member processes, accounting, I/O accounting, and limit-violation telemetry.

Shackles queries the complete typed state before editing and refreshes it after applying changes. For structures where partial edits could clear sibling or unknown bits, the Job Objects provider uses query–modify–set; other structures are written as complete, validated models. Unsupported classes are shown as unavailable instead of being emulated. In particular:

- modern Windows does not support `JobObjectSecurityLimitInformation`;
- limit-violation information is read-only telemetry;
- completion-port association is internal owner plumbing, not an arbitrary handle editor;
- disk I/O rate control uses separate APIs that Microsoft documents as unsupported on current Windows versions.

Validation, unsupported-feature, and conflicting-edit rejections happen before Shackles writes anything, so they leave the job unchanged. A native failure partway through an apply can leave earlier information classes in effect; Shackles then refreshes the job and says so. If a refresh finds restriction changes made outside an unsaved draft, Shackles keeps the draft and warns you: **Revert** loads the current settings, and **Apply** replaces them with the draft.

Shackles lists jobs that it created or that you explicitly open by name. The documented Windows API does not enumerate every Job Object on the system, so the UI does not pretend that it does. Job names are used exactly as typed: kernel object names are case-sensitive and keep surrounding spaces. `Local\Name` and `Name` refer to the same job, so opening or creating either one again selects the tab that is already open.

**Launch** passes the argument text to the executable exactly as typed through `CreateProcess`; Shackles never invokes `cmd.exe` or PowerShell. Batch scripts (`.bat`, `.cmd`) are rejected because `CreateProcess` runs them through `cmd.exe`, whose quoting rules differ from normal argument parsing, so argument text could be reinterpreted as commands.

The running-process picker reads each process's image path and creation time from the same process handle. If a PID now belongs to a process that started after the list was read, the picker shows it as not assignable and asks you to refresh, instead of pairing the new process with the earlier process's details. It hides other Shackles instances only when their full executable path matches this one; when Shackles runs under the `dotnet` host, only the current process is hidden.

The current app is intentionally session-scoped: it owns job handles while it is running and does not install a service. A named Job Object is a kernel object, not a durable policy file; it disappears after its last handle closes and its member processes exit, and it never survives a reboot. A future keeper/broker process would be the right extension for persistent ownership or on-demand elevated assignment.

## `SetInformationJobObject` support matrix

This table covers every information class currently listed by Microsoft for `SetInformationJobObject`. “Covered” means Shackles uses the newer documented superset instead of issuing the older call.

| Class | Shackles support |
| --- | --- |
| `2` — `JobObjectBasicLimitInformation` | **Covered by class 9.** Every class-2 limit is exposed through the extended-limit editor. |
| `4` — `JobObjectBasicUIRestrictions` | **Query and edit.** Includes all flags in the current Windows SDK, including IME and injection restrictions. |
| `5` — `JobObjectSecurityLimitInformation` | **Unsupported.** Windows 10 and later do not support this job-wide class; security limits must be applied to processes individually. Shackles does not emulate them. |
| `6` — `JobObjectEndOfJobTimeInformation` | **Query and edit.** Posting a notification is allowed only while this `JobObject` instance owns a live completion port. Shackles orders the class-6 and class-9 writes so that no intermediate state terminates members under a time limit that neither the old nor the requested settings would enforce. |
| `7` — `JobObjectAssociateCompletionPortInformation` | **Owned internally.** This is notification-lifecycle plumbing, not a user-editable restriction or raw handle field. |
| `9` — `JobObjectExtendedLimitInformation` | **Query and edit.** Process/job time, working set, process count, affinity, priority, scheduling, process/job memory, breakaway, unhandled-exception, kill-on-close, and subset-affinity controls. |
| `11` — `JobObjectGroupInformation` | **Covered by class 14.** The older group-ID-only representation is a subset of the group-and-affinity representation. |
| `12` — `JobObjectNotificationLimitInformation` | **Covered by class 33.** The v1 notification structure is a subset of v2. |
| `14` — `JobObjectGroupInformationEx` | **Query and edit.** Processor group and affinity-mask pairs are preserved together. Windows stores class-14 group affinities and the class-9 affinity mask as one setting, so an apply that changes the affinity mask leaves the groups Windows derives from it, and an apply that changes both is rejected before any write. Group numbers that do not exist on this system are rejected in the editor. |
| `15` — `JobObjectCpuRateControlInformation` | **Query and edit.** Disabled, rate, hard-cap, weight, and minimum/maximum modes, plus the notification flag. |
| `32` — `JobObjectNetRateControlInformation` | **Query and edit.** Outbound maximum bandwidth and DSCP tagging. |
| `33` — `JobObjectNotificationLimitInformation2` | **Query and edit.** Soft time, memory, and I/O-byte thresholds plus CPU, I/O, and network rate tolerances. |
| `34` — `JobObjectLimitViolationInformation2` | **Query only.** Microsoft's `SetInformationJobObject` page lists class 34, but the structure represents observed violation state and is queried to acknowledge/rearm notification-limit delivery. Shackles never writes it. |

I/O *rate enforcement* is not a `SetInformationJobObject` information class. It uses `SetIoRateControlInformationJobObject`, which Microsoft documents as unsupported starting with Windows 10 version 1607; Shackles therefore does not expose it. This is separate from class-33 I/O-byte thresholds and I/O-rate notification-tolerance fields.

Class 33 has one subtle time behavior: `PerJobUserTimeLimit` is relative to the job time already consumed. Windows provides no `PRESERVE_JOB_TIME` equivalent for this structure, so changing any sibling class-33 field while that time threshold is enabled rebases the effective threshold. Shackles avoids the native write when the complete class-33 model is unchanged, but a real sibling edit necessarily writes the whole structure and rebases the time value.

## Completion-port lifecycle

A genuinely new job gets a private I/O completion port automatically. Shackles owns and consumes that port, queries class 34 to acknowledge/rearm soft-limit messages, and detaches the port when the owning handle or app closes. A job opened by name remains in sampled-query mode because Windows does not provide a safe way to discover and adopt another application's port; the GUI does not replace it. Library callers may explicitly call `EnableNotificationDelivery`, but an opened job gains live delivery only if Windows accepts the new association, and only through a handle with `JOB_OBJECT_QUERY` access, because rearming soft-limit messages requires the class-34 query. The live-port badge is re-read on every refresh, so a port whose delivery loop has stopped is reported as sampled-only and `PostNotification` can no longer be newly selected.

Completion messages are a live convenience view, not an event ledger. Windows guarantees class-33 notification-limit messages, but other job messages are best effort, and associating a port with an already-active job can miss earlier process transitions. Refreshing the snapshot remains the authoritative way to inspect current membership and counters. Snapshot fields are gathered through several native queries and are therefore a close-in-time view rather than one atomic kernel transaction.

> [!WARNING]
> Closing Shackles detaches its owned completion port. If `PostNotification` is selected for a hard per-job user-time limit and no other live completion port is associated afterward, Windows falls back to terminating the job's member processes when that limit expires. Do not rely on `PostNotification` after the port owner exits.

## Important Windows behavior

- Assignment can fail because of process access rights, session boundaries, protected processes, existing incompatible job membership, UI restrictions, or nested-job rules.
- Adding several existing processes is not transactional. Shackles validates every PID in the batch before assigning any of them, but an earlier assignment cannot be undone if Windows rejects a later one.
- A parent job may impose a stricter effective limit than the values configured on the selected job. Shackles labels its view accordingly.
- UI restrictions are not a security sandbox. They do not restrict filesystem, registry, token, or code-execution access.
- Network rate control applies to outgoing traffic and can be owned by only one job in a nested hierarchy.
- CPU minimum-rate reservations are system-wide: the minimums configured across jobs must total no more than 10,000. Windows can also reject CPU-rate control with `ERROR_NOT_SUPPORTED` when Remote Desktop Services Dynamic Fair Share Scheduling is active.
- Shackles runs with the permissions of the current user and surfaces access-denied failures per process. If you deliberately start it elevated to manage another user's process, its job handles remain confined to that elevated instance.

## Existing tools

If a GUI is not important, [Process Governor](https://github.com/lowleveldesign/process-governor) provides a command-line experience for common CPU, memory, affinity, time, and priority limits. [System Informer](https://github.com/winsiderss/systeminformer) and [Process Explorer](https://learn.microsoft.com/en-us/sysinternals/downloads/process-explorer) are strong inspectors. [Microsoft Execution Containers (MXC)](https://github.com/microsoft/mxc) provides policy-driven execution with Windows fallback tiers and is a useful AppContainer, BFS, and sandbox compatibility reference. Shackles instead focuses on an interactive, mechanism-specific view of requested and effective state.

## Windows API references

- **Windows Endpoint Security Platform API Specification, Rev 3.2**, supplied
  with the WESP preview SDK
- [Windows Filtering Platform](https://learn.microsoft.com/en-us/windows/win32/fwp/windows-filtering-platform-start-page)
- [Application Layer Enforcement](https://learn.microsoft.com/en-us/windows/win32/fwp/application-layer-enforcement--ale-)
- [ALE layers](https://learn.microsoft.com/en-us/windows/win32/fwp/ale-layers)
- [WFP object management and dynamic sessions](https://learn.microsoft.com/en-us/windows/win32/fwp/object-management)
- [AppContainer isolation](https://learn.microsoft.com/en-us/windows/win32/secauthz/appcontainer-isolation)
- [`CreateAppContainerProfile`](https://learn.microsoft.com/en-us/windows/win32/api/userenv/nf-userenv-createappcontainerprofile)
- [`PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES`](https://learn.microsoft.com/en-us/windows/win32/procthread/attribute-list)
- [Create Process in Sandbox APIs](https://learn.microsoft.com/en-us/windows/win32/secauthz/createprocessinsandbox)
- [Job Objects overview](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects)
- [`SetInformationJobObject`](https://learn.microsoft.com/en-us/windows/win32/api/jobapi2/nf-jobapi2-setinformationjobobject)
- [`QueryInformationJobObject`](https://learn.microsoft.com/en-us/windows/win32/api/jobapi2/nf-jobapi2-queryinformationjobobject)
- [`AssignProcessToJobObject`](https://learn.microsoft.com/en-us/windows/win32/api/jobapi2/nf-jobapi2-assignprocesstojobobject)
- [`JOBOBJECT_NOTIFICATION_LIMIT_INFORMATION_2`](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-jobobject_notification_limit_information_2)
- [`JOBOBJECT_ASSOCIATE_COMPLETION_PORT`](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-jobobject_associate_completion_port)
- [`JOBOBJECT_CPU_RATE_CONTROL_INFORMATION`](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-jobobject_cpu_rate_control_information)
- [`SetIoRateControlInformationJobObject`](https://learn.microsoft.com/en-us/windows/win32/api/jobapi2/nf-jobapi2-setioratecontrolinformationjobobject)
- [Nested jobs](https://learn.microsoft.com/en-us/windows/win32/procthread/nested-jobs)
- [Job Object security and access rights](https://learn.microsoft.com/en-us/windows/win32/procthread/job-object-security-and-access-rights)

## Security notes

Shackles requests the minimum job, process, token, ACL, and policy rights needed for each operation, owns native resources with safe handles, validates input, and rechecks process identity before assignment to reduce PID-reuse mistakes. Launchers pass argument text to `CreateProcess` without invoking a shell and reject `.bat` and `.cmd` scripts, which Windows would run through `cmd.exe` with different quoting rules. AppContainer profile creation, ACL mutations, and BFS cleanup intent are journaled before they happen; ACL cleanup removes every explicit entry for the sandbox's unique SID from each tracked file, folder, or registry key, and Windows then removes the copies those entries passed to subfolders and subkeys. Shackles refuses to grant access to an object that has no ACL (a NULL DACL). Experimental feature state is queried, never written. WESP client connection requires high integrity, but WESP Blocking does not grant access or rewrite target file or registry permissions; it launches roots with the signed-in user's standard token unless **Launch elevated** is selected, and its rules and process context are client-session scoped, so an elevated root that ends Shackles also removes them. WFP policy changes require an elevated (administrator) process; Shackles uses block-only filters in a dynamic session and explicitly removes them on normal close. Shackles contains no credentials, cryptographic material, or certificate data.
