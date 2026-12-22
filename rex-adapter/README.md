# Glasswork Rex adapter (opt-in)

Shows the canonical, dismissal-aware My Day from the shared Glasswork host in a Rex block
(ADR 0029). Installing or updating Glasswork never edits your Rex config; this adapter is
loaded only if you add the snippet below yourself.

Files (shipped beside `Glasswork.exe` under `RexAdapter\`):

- `block.lua` - the read-only `local.glasswork.my_day` block.
- `bridge.lua` - runs `Host\Glasswork.Host.exe bridge` and pushes its JSON lines to the block.

Snippet for your own Rex `init.lua` (adjust `rex_exe` and the Vault path):

```lua
local glasswork = [[C:\Users\<you>\AppData\Local\Programs\Glasswork]]
rex.plugin{
  name = "glasswork",
  command = { rex_exe, "__internal", "lua-plugin", "--file", glasswork .. [[\RexAdapter\block.lua]], "--root", glasswork .. [[\RexAdapter]] },
  settings = {
    host_exe = glasswork .. [[\Host\Glasswork.Host.exe]],
    vault = [[C:\path\to\vault]],
    ui_state_path = [[C:\Users\<you>\AppData\Local\Glasswork\ui-state.json]],
  },
}
```

The bridge starts the host on demand and the host exits after its last client leaves. When the
host is unreachable or incompatible the block shows the state and stays read-only; it never reads
the Vault or UI state itself.

The bridge also accepts a `remove` JSON line on stdin (`commandId`, `observedDay`, `targets[]` of
`taskId`/`observedRevision`) and answers with an `outcome` line. While disconnected it answers
`Failed`; nothing is queued. The block itself has no dismissal key yet: it stays stale/read-only
until the Rex-side gesture is verified on a real Rex install.
