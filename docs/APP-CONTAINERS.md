# App Containers

The App Containers workspace launches a program inside a Windows
[AppContainer](https://learn.microsoft.com/en-us/windows/win32/secauthz/appcontainer-isolation),
a sandbox whose access is limited to what its identity, capabilities, and
explicit grants allow. It can only launch new programs: Windows cannot move a
running process into an AppContainer.

## Identity and capabilities

Each sandbox creates a unique profile and SID on its first successful launch and reuses that identity later. The workspace supports AppContainer or LPAC isolation, child and environment policy, network and resource capabilities, `enterpriseAuthentication`, additional capability names entered one per line, and explicit file or registry grants. Windows derives a capability SID from any name, so a misspelled capability name is accepted but grants nothing. Batch scripts (`.bat` and `.cmd`) cannot be launched directly because Windows runs them through `cmd.exe`, which parses arguments differently from other programs.

Network connectivity and `enterpriseAuthentication` are separate; SMB access still depends on normal share, filesystem, firewall, and domain policy. Children remain in the boundary, but Shackles tracks only directly launched roots.

## File and registry grants

File access has two explicit backends:

- **Host ACL grants** add a temporary allow ACE for the sandbox SID.
- **Brokered File System (BFS)** asks Windows to broker selected paths without changing their ACLs.

Registry grants always use temporary ACL entries. A registry grant covers the selected key and its subkeys, including existing ones; a whole hive such as `HKCU` cannot be granted. Keys are checked when added and can be entered with full or abbreviated root names or pasted from Registry Editor's address bar. Shackles refuses to grant access to an object that has no ACL (a NULL DACL), because everyone already has full access to it.

## Cleanup

Drafts do not change host state. Shackles journals cleanup intent before creating the profile or applying ACL or BFS policy, releases resource policy when the final directly tracked process exits or a launch fails, and reapplies it for a later launch. ACL cleanup removes every explicit entry for the sandbox's unique SID from each tracked file, folder, or registry key, and Windows then removes the copies those entries passed to subfolders and subkeys. A granted file, folder, or key that has since been deleted has nothing left to revoke and does not block cleanup.

Closing the tab or app also terminates directly tracked processes and deletes the generated profile. Incomplete cleanup keeps a **CLEANUP NEEDED** tab with **Retry cleanup**; the next run also attempts journal recovery. Support checks and recovery start in the background when the workspace first opens.

## Brokered File System (experimental)

BFS is intended to give an agent-style AppContainer access to selected existing host paths without rewriting each target's DACL. In BFS mode, Shackles adds the `AgenticAppContainer` capability checked by `bfs.sys` to the launched process token, then uses `bfscfg.exe` to associate path rules with the generated AppContainer profile. The capability makes the token eligible for brokering; the per-profile path rules grant the actual access. Neither step adds an ACE to the target.

Shackles discovers BFS at runtime, resolves the OS-shipped `%SystemRoot%\System32\bfscfg.exe` by absolute path, reports whether `bfs.sys` is present, and never falls back silently to ACL mutation. Read/run rules are brokered read-only, read/write/delete rules are brokered read/write, directory rules include descendants, and policy is cleared by AppContainer profile name. The one exception follows MXC: a rule for the root of the Windows system drive (normally `C:\`) is added without inheritance, so it does not extend to the rest of the drive.

> [!WARNING]
> BFS and `bfscfg.exe` are observable Windows components, but their policy contract is experimental and partially documented. Tool presence means only that Shackles can attempt the operation. [Microsoft MXC currently compiles its BFS tier out](https://github.com/microsoft/mxc/blob/main/docs/process-container/os-version-support.md) because `bfscfg.exe` can deadlock Windows 11 25H2. Shackles requires explicit confirmation, waits at most ten seconds for each tool invocation, journals uncertain policy, and retains the profile when clearing fails. A kernel-side stall can outlive that timeout; use a disposable test machine.

The command mapping and lifecycle follow [MXC's `FileSystemBfsManager`](https://github.com/microsoft/mxc/blob/main/src/backends/appcontainer/common/src/filesystem_bfs.rs); the required token capability follows [MXC's AppContainer launcher](https://github.com/microsoft/mxc/blob/main/src/backends/appcontainer/common/src/appcontainer_runner.rs). Automated tests use an injected configurator and do not execute `bfscfg.exe`.

This direct AppContainer + `bfscfg.exe` mode is separate from the [Experimental Sandboxes](EXPERIMENTAL-SANDBOXES.md) workspace. That workspace submits native path rules through the probed SBOX/processmodel contract and leaves their implementation and lifetime to Windows; Shackles does not run `bfscfg.exe` for those launches.

## Windows references

- [AppContainer isolation](https://learn.microsoft.com/en-us/windows/win32/secauthz/appcontainer-isolation)
- [`CreateAppContainerProfile`](https://learn.microsoft.com/en-us/windows/win32/api/userenv/nf-userenv-createappcontainerprofile)
- [`PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES`](https://learn.microsoft.com/en-us/windows/win32/procthread/attribute-list)
