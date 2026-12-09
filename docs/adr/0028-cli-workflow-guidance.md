# ADR 0028: Versioned Glasswork CLI workflow guidance

## Status

Accepted

## Context

The five supported Glasswork task workflows—start work, resume, wrap up,
My Day planning, and sprint import—need one maintained policy source across
CLI and MCP hosts. A CLI package must describe only the operations and managed
write guarantees it actually supplies. MCP remains a supported public
transport, including for hosts without shell execution.

The CLI adds capability reporting to the existing MCP capability contract.
Transport selection and write recovery are different concerns: a rejected
mutation is not an access failure, and an uncertain response cannot establish
whether a mutation took effect.

## Decision

1. Author the bootstrap and workflow guides in `guidance/cli/`. Package those
   exact resources with the CLI and expose them as read-only MCP guidance
   resources. Each component's manifest identifies the version supplying its
   guidance.
2. Keep the canonical `glasswork` skill and the five existing workflow skills
   thin and repository-owned. Compatibility skills retain their names,
   metadata, and triggers, then route through the canonical skill to the
   matching installed component guide. Installing compatibility skills is an
   explicit opt-in; replacing an existing skill requires `-Force`.
3. Prefer CLI operations when shell execution is available. Use MCP when the
   shell/CLI is unavailable or the host explicitly selects MCP. MCP-only hosts
   retrieve the same supported versioned guidance through the server's
   `glasswork://guidance/*` resources.
4. Report actual CLI command and managed-write capabilities locally. This is
   additive terminology and discovery, not a change to the MCP handshake, a
   transport negotiation protocol, full MCP parity, or a mechanism for
   downgrading safety.
5. Never change transports to bypass a rejection, missing precondition,
   stale Resource Revision, or permission boundary. After an uncertain write,
   reconcile using the original mutation identity and managed reads/replay
   before deciding whether another mutation is needed.
6. Preserve the existing shared managed-operation boundary, workflow
   authority, task lifecycle semantics, and external ADO/Microsoft 365
   integrations. The CLI remains a .NET tool and does not require the Windows
   app or an MCP server process.

## Consequences

- Installed guides are version-matched and available without a configured
  Vault; task operations still fail closed when no valid Vault is resolved.
- CLI help and capability discovery describe only installed CLI behavior.
  MCP's existing handshake/tool contract remains independent and unchanged.
- Compatibility entry points can be deliberately refreshed from the
  repository without automatically replacing personal skill copies.
- CLI/MCP process acceptance must cover equivalent managed outcomes,
  rejection boundaries, and uncertain-write recovery; quoted guide text alone
  is not workflow evidence.
- The tool and shared-operation checks are applicable on Windows and Linux
  with the required .NET runtime. WinUI app behavior is outside this decision.

## References

- Parent specification: [#619](https://github.com/tjegbejimba/Glasswork/issues/619)
- Qualification slice: [#626](https://github.com/tjegbejimba/Glasswork/issues/626)
- [ADR 0007: standalone MCP and managed mutation contract](0007-mcp-server.md)
- [Capability discovery terminology](../../GLOSSARY.md)
- [CLI and workflow guide](../agent-cli.md)
