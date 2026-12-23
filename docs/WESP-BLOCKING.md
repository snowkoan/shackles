# WESP Blocking

WESP Blocking is Shackles' proof-of-concept integration with the Windows
Endpoint Security Platform (WESP). It launches or selects an application under
a default-allow policy and asks WESP to deny only the file, registry, and child
process operations selected in the workspace.

This workspace is intended for WESP development and enforcement experiments on
a disposable test machine. WESP is a preview interface, and its API and native
data layouts may change.

## What it is—and is not

WESP Blocking:

- starts a launched root with the signed-in user's standard (non-elevated)
  token, as Explorer would, unless **Launch elevated** is selected, and leaves
  a selected running process on the token it already has (see
  [Root launch token](#root-launch-token));
- does not use a broker, an AppContainer, or a Job Object;
- does not change filesystem or registry ACLs;
- installs client-session WESP rules that apply only to processes carrying the
  session's private context value;
- returns access denied for matching operations; and
- allows everything not covered by an installed rule.

It is not a complete sandbox or a containment boundary. In particular, it does
not isolate identity, network access, the desktop, inherited handles, or work
performed by an already-running broker process.

## Requirements

WESP is optional: Shackles builds and publishes without its client DLL, and
other workspaces remain available. Using the WESP workspace requires:

- an x64 Windows test system supported by the WESP preview 1.0.0 package;
- the matching WESP 1.0 driver installed and the `wesp` driver service running;
- test-signing enabled for the current boot when required by the preview
  driver;
- Shackles running as administrator with a high-integrity process token; and
- an x64 `espclient.dll` compatible with the API surface and layouts used by
  Shackles.

Do not run two Shackles WESP Blocking sessions at the same time. Shackles uses
a stable WESP client registration, and another active instance can prevent a
new client session from being registered or connected.

Shackles selects the client DLL in this order: an explicit
`SHACKLES_WESP_CLIENT_DLL` path, `espclient.dll` beside `Shackles.exe`, then
`%SystemRoot%\System32\espclient.dll`. An explicit override takes precedence
even if that path is missing or unusable. SDK developers should revalidate the
interop layout tests before substituting a client built from different headers.

For local builds, place an authorized x64 WESP 1.0 client at the repository-root
path `local-dependencies\wesp\espclient.dll`. The file is ignored by Git and is
copied to build and publish output only when present. The source directory is
not a runtime search location; rebuild to copy a newly supplied DLL, or place it
beside the running application. See the
[local dependency instructions](../local-dependencies/wesp/README.md). A local
SDK copy does not establish public redistribution rights; follow the SDK's terms
before distributing it.

The support indicator checks that a usable client DLL and the baseline session
exports are present. It does not prove that the driver is running or that every
configured rule is supported. Shackles checks the draft-specific exports and
driver-facing capabilities when the first blocking session is started.

## Setting up WESP 1.0

Before upgrading the driver, use a clean test machine or unregister **all WESP
clients**, including clients belonging to other tools. WESP 1.0 does not support
upgrading persisted rules; rules left by an older release can cause a bugcheck
with the new driver. Closing a Shackles session unregisters its own client, but
does not clean up other clients. Shackles' startup reset happens after boot and
cannot substitute for pre-upgrade cleanup.

Use the client DLL and driver from the same WESP release. For a manual lab
installation, follow the supplied `wesp-preview-1.0.0-lpp-release-notes.pdf`:
copy `wesp.sys` to `%SystemRoot%\System32\drivers`, copy `espclient.dll` to
`%SystemRoot%\System32`, import the supplied `install_wesp_driver.reg`, and
reboot. An override or app-local DLL takes precedence over the system copy, so
replacing only the system copy may not update Shackles' client. Early-boot ELAM
debugger setup is separate from this client-session workspace.

The supplied `WESP-enablement-instructions.pdf` describes a separate route for
supported Windows 11 Insider Beta builds. Its reference build is `26200.9568`;
later preview updates have different build numbers. Run the
architecture-appropriate `WespEnablementTool.exe -enable` as administrator, then
reboot. The documented test-signing path disables Secure Boot, enables test
signing with `bcdedit /set testsigning on`, and reboots again; follow the
supplied instructions on a disposable test machine. Retail enablement requires
the client's approved EKU in the deployed
Code Integrity policy. The Insider tool and test-signing route do not replace
that retail requirement.

## Using the workspace

1. Open the **WESP Blocking** workspace and wait for the client support check.
   If the client DLL is missing, setup instructions appear before elevation.
   Supply an authorized x64 WESP 1.0 `espclient.dll` beside the running app and
   select **Refresh support**, or supply it in the local dependency directory
   and rebuild. Resolve any DLL load or missing-export error before continuing.
2. Once the client is available, select **Open WESP Blocking as administrator**
   if the current process is below high integrity. This opens a separate
   elevated copy directly on this workspace; the original window and its other
   workspace state remain open. Policy controls require high integrity. In the
   elevated window, wait for the support check or use **Refresh support** again.
3. On the **Files** tab, add any existing folders that should be protected and
   choose one of these modes:
   - **Blocked** denies configured reads, opens, and changes.
   - **Read-only** permits ordinary reads but denies creation and modification.
   Select **Block access to UNC paths** if the process tree should be denied
   access to MUP-backed network paths such as `\\server\share`.
4. On the **Registry** tab, add keys and choose **Blocked** or **Read-only**.
   The key does not need to exist. Accepted forms include `HKCU`, `HKLM`,
   `HKCR`, `HKU`, and canonical `\REGISTRY\MACHINE` or `\REGISTRY\USER`
   paths. `HKCC` must be supplied as its explicit canonical native path.
5. On the **Child applications** tab, enter each executable name whose launch
   should be blocked, such as `powershell.exe`. No matching file needs to exist.
   Browsing or pasting a full path is only a convenience; Shackles keeps the
   final name. Matching is case-insensitive but otherwise exact, including the
   extension, so selecting any existing copy of `powershell.exe` also blocks a
   child named `powershell.exe` from another folder.
6. To launch a new root, choose the **Root application**, and optionally enter
   arguments and a working directory. Leave the working directory blank to use
   the root application's folder. Paths may be pasted with the surrounding
   quotes that Explorer's **Copy as path** adds. Batch scripts (`.bat`, `.cmd`)
   cannot be the root; choose `cmd.exe` and pass `/c` followed by the quoted
   script path as arguments. Leave **Launch elevated** cleared unless the root
   must run as an administrator. Select **Start WESP Blocking and launch**;
   Shackles creates the process suspended and resumes it only after attaching
   the WESP policy context.
7. To use applications that are already running, select **Start WESP Blocking
   with running processes…**. Search or refresh the same running-process picker
   used by the Job Objects workspace, select one or more processes, and choose
   **Apply selected**. A root application is optional, so this can create an
   attach-only session. When a session is active, use **Apply to running
   processes…** to add more processes.
8. While the session is active, the policy and any configured root application
   are fixed. A session with a root can launch it again with different arguments
   or a different working directory. An attach-only session cannot launch a root;
   close it first if a launch is needed.
9. Use **Processes using this session** and **Session activity** to review
   selected processes, root launches, successful child-process creation, and
   operations WESP reports as blocked. File and registry entries show the
   process that attempted the operation, the observed target, and the
   configured rule when WESP supplies those details. Child-launch entries name
   the process that started the launch and show the child as **Blocked child**
   or **Child process** on the target line. If WESP does not report the
   launching process, the entry names only the child, with the same label. Use
   **Save logs…** to export the retained feed, then select **Close blocking
   session** when finished.

Before a session is active, **Reset draft** clears the configured rules and
launch fields without starting anything. After a successful close, the final
session-activity rows remain visible for review until the draft is reset or a
new session starts. They can still be saved after the session has closed.

If a blocked folder overlaps a read-only folder, the blocked rule wins in the
overlapping portion.

### Root launch token

Shackles must be elevated to connect to WESP as a client, but enforcement does
not depend on the target's token: rules match the session's private process
context value. The root therefore does not need, and by default does not get,
Shackles' administrator token.

When Shackles is elevated, it creates the root as a child of the signed-in
user's desktop shell (normally Explorer) by using the
`PROC_THREAD_ATTRIBUTE_PARENT_PROCESS` attribute. The root inherits the shell's
standard user token, as if it had been started from Explorer, while Shackles
still creates it suspended and tags it before its first instruction runs. Tools
such as Task Manager show Explorer as its parent. Before using the shell,
Shackles checks that it runs as the same account as Shackles and is not itself
elevated. The launch stops with an explanation, and nothing is started, when:

- no desktop shell is running;
- the shell belongs to another account, which happens when Shackles was
  elevated with a different administrator's credentials; or
- the shell is elevated, which happens when User Account Control is off or the
  built-in Administrator account is signed in.

**Launch elevated (inherits Shackles' administrator token)** is an explicit
opt-in for roots that must run as an administrator. An elevated root starts
from an administrator baseline: outside the configured rules it can change
machine-wide locations such as `HKLM` and `Program Files`. It can also end
Shackles. Ending Shackles disconnects its WESP client, which removes every rule
in the session and leaves the tagged process tree running without restriction.

If Windows does not report Shackles as elevated, the root receives Shackles'
own token. The launch notice and the **Root application started** activity row
state which token the root received.

## Rule semantics

Users enter normal literal paths. Shackles escapes WESP pattern metacharacters
and creates separate case-insensitive matches for the configured object and its
descendants. A folder such as `C:\Data` therefore covers `C:\Data` and
`C:\Data\...`, but not `C:\Database`. Named streams attached directly to the
folder root are covered separately.

Folders may be entered as drive-letter or UNC paths, or as their `\\?\` and
`\??\` forms; Shackles resolves `.` and `..` segments in all of them. Device
namespace paths (`\\.\C:\Data`), volume GUID paths (`\\?\Volume{…}\Data`), and
`GLOBALROOT` paths are rejected because WESP compares rules with drive-letter
and UNC paths, so such a rule would never match. Shackles does not resolve
`subst` or mapped drives, junctions, or symbolic links to their targets; protect
the path the application actually uses.

### Blocked folders

A blocked folder rule denies the root and its descendants for the blockable
WESP file events used by this POC, including file create/open, reads, writes,
file mappings, file-information queries and changes, directory enumeration,
security and extended-attribute changes, filesystem controls, and file locks.
It also blocks relevant rename operations involving the protected tree.

### Read-only folders

Read-only rules are designed to cover both new-file creation and modification
of existing files through the `IRP_MJ_CREATE` path:

- WESP's pre-create event denies create, replace, overwrite, truncate, and
  delete-on-close requests before the filesystem performs a destructive
  operation.
- WESP's post-create event denies an otherwise successful open that requested
  modification rights, causing the original open to complete with access
  denied.
- Separate rules deny direct writes, writable mappings, file-information and
  security changes, extended-attribute changes, and filesystem controls.
- Rename rules protect the configured tree and its ancestors so the protected
  subtree cannot simply be moved out from under its configured path.

Ordinary read opens remain allowed.

`FILE_OPEN_IF` is denied because it can create a file when the target is absent.
As a result, an application that uses a create-or-open API for read-like access
to an existing file can also be denied; use a pure open operation when testing
ordinary reads.

### UNC paths

The UNC option blocks the normalized NT path `\Device\Mup` and its descendants
using the same full blocked-file event set. The claim is limited to paths that
WESP reports through that MUP namespace; other redirectors or path aliases may
need separate testing.

### Registry keys

Registry rules are matched against canonical native paths and include the
configured key and descendants. Shackles translates common hive aliases before
installing rules:

- `HKCU` resolves to the SID hive of the account running Shackles;
- `HKCR` expands to the corresponding user and machine class roots; and
- `HKU\<SID>` resolves to that SID's hive.

A user's `Software\Classes` subtree is a separate `<SID>_Classes` hive mounted
beside the user hive rather than beneath it. A rule on a user hive root or on
its `Software` key, entered as `HKCU`, `HKCU\Software`, `HKU\<SID>`,
`HKU\<SID>\Software`, or the canonical `\REGISTRY\USER\<SID>` forms, therefore
also covers `\REGISTRY\USER\<SID>_Classes`. A rule on `Software\Classes` or one
of its descendants is mapped to the corresponding path in that hive.

`HKCU` and `HKCR` rules follow the account running Shackles. If Shackles was
elevated with another administrator's credentials, that account is not the
signed-in desktop user, and processes selected from the desktop read and write
the desktop user's hive instead. When the policy contains `HKCU` or `HKCR`
rules, Shackles compares its account with the desktop shell's and shows a
warning when they differ or the shell cannot be inspected. Use
`HKU\<desktop user SID>\...` to protect the desktop user's keys in that case.

Blocked keys deny reads, enumeration, opens, and mutations for the registry
events exposed by the tested WESP client. Read-only keys allow queries,
enumeration, and save operations while denying write-capable opens, key/value
changes, security changes, and other supported mutations.

For both modes, Shackles also blocks tagged processes from renaming each
ancestor of a configured key, up to and including the hive key such as
`\REGISTRY\MACHINE\Software` or `\REGISTRY\USER\<SID>`. Otherwise a process
could rename a parent key and move the protected subtree out from under its
configured path. Renaming unrelated sibling keys remains allowed.

Read-only registry rules also deny create-key events. The tested preview cannot
distinguish a pure create from a create-or-open call early enough, so a caller
that uses a create-or-open API merely to read an existing key can also be
denied.

### Child applications

Child-process rules compare the case-insensitive final image name, not the full
path. Aside from case, the comparison is exact and includes the extension. A
bare name is sufficient and no file needs to exist; full-path entry and Browse
are input conveniences only. The block applies when a tagged process attempts
to create the child; it does not block loading a DLL with the same name.

## Design and lifecycle

At startup, Shackles checks for a high-integrity token before changing WESP
registration state. It locates and loads the client DLL and verifies the exports
required by the draft policy. The client DLL is loaded once per Shackles process,
and every WESP function binds to that copy. If **Refresh support** later selects
a different copy, for example after a new DLL is placed beside the app, the
support indicator asks for a restart instead of mixing functions from two
copies. Before installing anything, it requires WESP to
remove Shackles' prior stable registration, registers and connects a fresh POC
client, then explicitly removes all rules for that connected client. Startup
stops before new rules are installed if any of those cleanup steps cannot confirm
a clean state. This handles state left by a prior crashed process; WESP itself
automatically disconnects a client when its owning process exits.

An active client in another Shackles instance cannot be taken over. WESP rejects
unregistration while that client remains connected, so Shackles reports the
conflict and leaves the existing session alone.

After connecting, Shackles checks the event and built-in file/registry property
capabilities needed by the configured rules. It then creates a random nonzero
policy ID and builds filters that compare Shackles' private process context key
to that per-session value. Every file and registry block rule includes that
process filter, so the rules do not apply to unrelated processes.

The complete rule set is submitted in one WESP update. Shackles can then create
the root process suspended, with the token described in
[Root launch token](#root-launch-token), attach the policy context, and resume
its initial thread. If tagging fails, the suspended process is terminated rather
than being allowed to run outside the policy. If Windows cannot confirm that it
ended, the error names the process ID so that it can be ended manually.

For a selected running process, Shackles captures its PID and creation time in
the picker, asks WESP for a reference to that process, and verifies both values
from the referenced WESP object immediately before setting the context. This
prevents a recycled PID from silently tagging a different process. Applying the
context affects subsequent covered operations. It cannot undo earlier access,
close an existing handle or mapping, or retroactively tag descendants that are
already running.

For an allowed child launch, a process-create rule propagates the same context
to the new process. A following notification rule confirms that the child
carries the context and supplies its image name and PID, together with those of
the process that created it, to the session activity feed. If WESP cannot
establish the tag, a final rule blocks the launch. Rules
that block configured child image names run before propagation.

Rules, process context, and the asynchronous activity queue use WESP
client-session lifetime. Closing a session first asks Windows to terminate only
the root processes launched by Shackles. Processes selected while already
running are never terminated. Once the launched roots have stopped, Shackles
removes the rules, closes the activity queue, disconnects, and unregisters the
client. Disconnecting the activity queue waits for any activity callback that is
still running, so its notification buffers are released only afterward. If a
launched root remains, or WESP cannot remove the activity queue's state callback
or disconnect the queue, Shackles reports **Cleanup needed** and retains the
remaining session state so cleanup can be retried.
Selected processes stay listed under **Processes using this session** until the
rules have been removed or the session has closed, because the rules still apply
to them while cleanup is needed. Other close errors are reported even when the
session has closed.

The supplied `WESP_Boot_Recovery_Partner_Guidance_Sept28.pdf` says that three
failed boots trigger deletion of the entire persisted WESP store without
notifying clients.
Shackles uses client-session resources and recreates its policy on each new
session; it does not replay persistent rules after boot. A missing prior
registration is accepted during startup cleanup, so store recovery already
fits that lifecycle.

Future descendants are policy-tagged but are not tracked as a lifetime group.
When the session closes successfully, selected existing processes and surviving
descendants may continue after the rules are removed.

The session activity feed records Shackles' successful root launches and
applications selected while running directly. Blocked operations and successful
child-process creations are supplied through WESP's asynchronous notification
queue, so those entries can be delayed or dropped under queue pressure. Shackles
retains only a bounded recent list.
The activity capture status keeps session-wide counts of known losses: reports
that the queue was full or under memory pressure, notifications that could not
be decoded, notifications that matched no rule in this session, and
notification buffers that could not be completed or rearmed. A buffer whose
completion or rearm WESP aborts because the session is closing is not counted.
A later status change does not clear those counts. Capture is reported as
stopped only when no notification buffer remains armed.
With a validated notification layout, a blocked entry reports the observed
file, registry key, or process image separately from the configured rule that
matched. If a target is absent from the payload, the row says that it is
unavailable instead of substituting the configured rule. Registry value events
identify the containing key rather than the value name, and rename events
currently identify the current/pre-rename object rather than the destination.
Notification delivery is diagnostic and is not part of enforcement.

For a child launch, WESP reports the process being created. Shackles also
requests the process that owns the creating thread. It does not use the child's
reported parent, because a creator can choose that parent with
`PROC_THREAD_ATTRIBUTE_PARENT_PROCESS`, as Shackles' own root launch does. When
WESP includes the creating process, the row names it with its PID and lists the
child on the target line as **Blocked child** or **Child process** with the
child's PID. When WESP omits it, or reports neither its PID nor its image path,
the row falls back to naming the child with those labels. A creator reported
with a PID but no image path is shown as `Unknown process`.

**Save logs…** writes the current retained feed as a UTF-8 tab-separated file.
It includes the root application, connected WESP client version, a compact
policy summary, the activity capture status with its loss counts, and stable
columns for time, status, resource type, operation, process role, process name
and PID, creator process name and PID, observed target, configured rule, and
WESP event ID. The process role is `Actor` for the process that performed the
operation and `NewProcess` for the child named by a child-launch row. The
creator columns name the process that started a child launch and are empty for
other rows and when WESP did not report it. Directly recorded root-launch and
existing-process rows have no WESP event ID. Fields that begin with `=`, `+`,
`-`, `@`, a tab, or a carriage return are prefixed with an apostrophe so that
spreadsheet programs treat them as text. The log is written to a temporary file
in the destination folder and then moved into place, so a failed save leaves an
existing file unchanged.

Saving refreshes the in-memory feed first when the session is active. The file
is still a point-in-time snapshot: delayed notifications that arrive after it
is written appear only in a later export.

## Compatibility and versioning

The current managed interop profile and its layout tests target the x64 WESP
preview 1.0.0 release headers and client package. The *Windows
Endpoint Security Platform API Specification, Revision 3.2* remains a reference
for the API concepts; the supplied 1.0 headers define the pinned native layouts.

The package release label is separate from native DLL version metadata. Its
`espclient.dll` reports file version `0.1.0.158348338` and product version
`0.1.0.158348338+04996f13`; seeing those values in a Shackles session is expected
for this WESP 1.0 package.

Shackles reads the connected DLL version and shows it in the session. It does
not reject a client only because its file-version metadata differs. A version
outside the tested profile produces a warning, while required exports,
driver-reported event capabilities, and built-in property support determine
whether the configured rule set can proceed.

Shackles dereferences the extended process-notification payload only when the
connected DLL matches the validated layout profile. With an unvalidated DLL,
enforcement remains enabled and header-level activity rows are retained, but
their process and target are shown as unavailable until that layout is reviewed
and added to the interop profile.

Process context keys are an extensible property namespace rather than built-in
process properties. Shackles therefore validates context-key support through
the filter, rule, and tagging operations that actually consume the key; it does
not pass an encoded context-key ID to the built-in process-property support
query.

A capability check cannot prove that a changed native layout is binary
compatible. When testing a new WESP package, update and run the ABI layout tests
before treating a successful connection as validation.

## Troubleshooting

### Shackles reports that WESP is unavailable

- If the DLL is missing, WESP stays unavailable and the page shows local setup
  instructions. Supply the DLL, then select **Refresh support**; elevation is
  required afterward to start a session.
- Confirm that the app-local `espclient.dll` is beside `Shackles.exe`, or that
  a compatible copy exists in `%SystemRoot%\System32`.
- Confirm that Shackles is running as an x64 process.
- If using `SHACKLES_WESP_CLIENT_DLL`, confirm that it contains a valid absolute
  path to the intended x64 DLL.
- A missing-export error usually means the DLL does not expose the API surface
  required by the configured policy.
- A DLL that is present but cannot load must be replaced with a usable x64
  client. Confirm the selected path, then use **Refresh support** again.
- If the indicator asks for a restart, Shackles has already loaded a different
  copy of the client DLL. Restart Shackles to use the newly selected copy.

### The root application does not start because of the desktop shell

By default Shackles starts the root with the desktop shell's standard user
token. Sign in to the desktop as the account that runs Shackles, keep Explorer
running, and keep User Account Control enabled. If the root really must run as
an administrator, select **Launch elevated** and accept the consequences
described in [Root launch token](#root-launch-token).

### Shackles warns about HKCU or HKCR rules

Shackles is running as a different account from the desktop shell, or it could
not inspect the shell. `HKCU` and `HKCR` rules protect the hive of the account
running Shackles. Replace them with `HKU\<SID>\...` paths for the account whose
keys should be protected.

### Starting WESP Blocking reports access denied

Restart Shackles with **Run as administrator**. Membership in the Administrators
group is not enough when the running process still has a medium-integrity token.

### Registration or connection fails

- Confirm that test-signing is enabled for the current boot.
- Confirm that the `wesp` driver service is installed and running.
- Close any other Shackles instance with an active WESP Blocking session.

Shackles queries the known `wesp` service when formatting these failures and
reports whether it appears running, stopped, absent, or could not be checked.

### A capability or rule-creation check fails

The connected client and driver do not provide something required by the draft
policy, or a new preview package has changed an API contract. Record the exact
operation and HRESULT. Retest with the client DLL supplied with that driver and
run the WESP unit and ABI tests before changing interop definitions.

## Known boundaries

The current claim is limited to tested, direct operations performed by the
tagged process tree. Important gaps include:

- a root started with **Launch elevated**, which keeps administrator rights
  outside the configured rules and can end Shackles, removing every rule;
- a single-instance application that receives work before its existing process
  is selected and tagged;
- inherited handles, already-open objects, and pre-existing file mappings;
- brokered operations performed by an untagged process;
- reparse points, hard links, path aliases, registry links, and WOW64 registry
  views that may produce an unexpected normalized identity;
- renamed or copied aliases of a blocked child executable, because child rules
  match only the configured final image name;
- the identity of the process that attempted a child launch when WESP omits the
  creating thread's owning process from the notification;
- DLL and other image loads, which are not child-process creation;
- WESP's File Query Open event, which the tested preview does not make
  blockable;
- enumeration of a protected folder's parent, which can still reveal the
  protected folder's directory entry;
- several registry operations not exposed as blockable rules by the tested
  client, including setting key information, querying multiple values,
  unloading a hive, and flushing a key; and
- inbound rename or load destinations that require further adversarial testing.

Use the workspace to study WESP behavior, not to protect secrets from hostile
code.

## Safe verification checklist

Use disposable folders, files, and registry keys. Avoid selecting Windows,
program installation, or real profile-data roots for an initial test.

- [ ] Start Shackles as administrator and verify that WESP support is detected.
- [ ] Launch a harmless root with **Launch elevated** cleared. In Task Manager's
  **Details** tab, confirm that its **Elevated** column says **No** and that
  the launch notice names the standard user token.
- [ ] Start a session with a harmless existing process, confirm that later
  covered operations are blocked, then close the session and confirm that the
  selected process remains running.
- [ ] Add a disposable blocked folder. From the launched application, confirm
  that reading an existing test file and creating a new file both fail with
  access denied.
- [ ] Add a separate disposable read-only folder. Confirm that reading succeeds,
  while overwriting, appending, deleting, renaming, and creating a new file
  fail.
- [ ] Add a disposable `HKCU\Software\...` test key as read-only. Confirm that a
  query succeeds while setting a value and creating a child key fail. Repeat in
  blocked mode and confirm that the query is denied.
- [ ] Select a harmless child executable to block and confirm that the launched
  process cannot start another copy of that image name from any folder.
- [ ] If UNC blocking is enabled, confirm denial against a harmless test share
  rather than production data.
- [ ] Check that **Session activity** shows the root process, a harmless allowed
  child process, and useful blocked-operation entries with process and target
  names. Save the feed and confirm that the tab-separated log includes the same
  targets and configured rules. Treat missing WESP-notification rows as a
  notification limitation rather than an enforcement result.
- [ ] Close the blocking session and verify that roots launched by Shackles stop,
  selected existing processes remain running, and the workspace no longer
  reports an active or cleanup-needed session.
