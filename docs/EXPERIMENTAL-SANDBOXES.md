# Experimental Sandboxes

The Experimental Sandboxes workspace launches programs through Windows'
experimental
[Create Process in Sandbox APIs](https://learn.microsoft.com/en-us/windows/win32/secauthz/createprocessinsandbox).
Windows itself applies and enforces the sandbox policy. Like App Containers, it
can only launch new programs.

> [!WARNING]
> This API is experimental and build-dependent. The support query is authoritative; Shackles never writes feature overrides or fabricates support.

## Support detection

This launch-only workspace calls `Experimental_CreateProcessInSandbox` directly, with no MXC or AppContainer fallback. Shackles probes the exports and `Experimental_QuerySandboxSupport` at runtime, disabling **New sandbox** unless Windows advertises process creation. When the query export exists, its answer is final; if the query itself fails, support is reported as undetermined. Only builds without the query export fall back to a create call with no command line or policy, which enables launches only if Windows reaches argument validation (`ERROR_INVALID_PARAMETER`). Any other result keeps **New sandbox** disabled, and a process the fallback probe unexpectedly creates is terminated.

That experimental status is the reason the workspace probes and explains the mechanism, not a reason to compile it out. The same principle applies to other OS-shipped restriction facilities that Shackles may add: include the exploration surface when practical, detect it at runtime, and keep unsupported actions unavailable without disguising why.

## Policy

The current policy covers optional AppContainer/LPAC identity, integrity, Win32k and UI limits, native filesystem rules, network/proxy capabilities, and environment handling. Native path rules do not change host ACLs. Each directory can appear in a sandbox's policy only once. The optional read-only access to the target's directory and read/write access to an explicit working directory apply to that launch only; they are not added to the tab's policy and never override a policy rule for the same directory.

Deny rules and proxy mode are rejected before launch when Windows does not advertise them (support bits `0x2` and `0x4`). If Windows rejects the clean environment block, the launch fails rather than silently inheriting Shackles' environment. Batch scripts (`.bat`, `.cmd`) are rejected; launch `cmd.exe /c` explicitly instead. Each launch receives a separate OS-managed job whose handle the API does not expose.

This workspace is separate from the BFS mode of the [App Containers](APP-CONTAINERS.md#brokered-file-system-experimental) workspace: native path rules are submitted through the probed SBOX/processmodel contract, and Shackles does not run `bfscfg.exe` for these launches.

## Enablement research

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
