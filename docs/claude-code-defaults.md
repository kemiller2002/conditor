# Claude Code defaults for governed repositories

Every scaffolded (governed) repository receives a small, versioned set of
Claude Code defaults from `conditor init` (Praxis issue #316,
`DF-CON-2026-A009`, CON-378..CON-381). The defaults are
`ClaudeDefaults` in `src/Conditor.Core/ClaudeConfiguration.fs`, currently
**Claude defaults v1**.

## What is distributed

| File | Ownership | Behaviour |
| --- | --- | --- |
| `CLAUDE.md` | seed | A thin entry point that points to `AGENTS.md`. Written only when the repository has no `CLAUDE.md`. An existing one is never read, compared or changed. |
| `.claude/settings.json` | partially managed | Conditor's defaults are merged into the file on every `init`. The merge is additive: it never removes or changes anything the repository already has. |

The v1 settings defaults:

```json
{
  "$schema": "https://json.schemastore.org/claude-code-settings.json",
  "model": "sonnet",
  "permissions": {
    "deny": [
      "Read(./.env)", "Read(./.env.*)", "Read(./**/.env)", "Read(./**/.env.*)",
      "Read(./**/node_modules/**)", "Read(./**/bin/**)", "Read(./**/obj/**)",
      "Read(./**/*.min.js)", "Read(./**/*.min.css)"
    ]
  }
}
```

Claude defaults v1 first shipped in Conditor 0.10.31. Release 0.10.30 was
cut on 2026-11-25, before conditor#148 (CON-378..381) merged on 2026-11-30, so
a repository scaffolded or initialised by 0.10.30 has no `model` and no read
denies in its `.claude/settings.json`. Upgrade to 0.10.31 or later and run
`conditor init` again: the merge is additive, and adds the missing defaults
without changing anything the repository already has.

The `fsharp-limen-web` scaffold also adds its toolchain allow-list, the
destructive-command denies and the auto-mode rule. Its settings already
contain every v1 default.

The deny list never names CSV, JSONL, lockfiles, logs or generated
requirements. Those can be authoritative evidence, and an agent must be able
to read them.

## Merge rules (preserving local additions)

Conditor merges its defaults into the existing file as follows:

- **Keys Conditor does not set:** a key only the repository has (`env`,
  `hooks`, `autoMode` and so on) is kept unchanged.
- **Missing keys:** a key only the defaults have is added.
- **Objects:** an object present on both sides (for example `permissions`)
  is merged recursively by these same rules.
- **Lists:** a list present on both sides (for example `permissions.deny`) is
  unioned. The repository's entries are kept first, in their order. Each
  default entry the list does not already contain is appended.
- **Single values:** for any other pair, the repository's value wins. A
  repository that sets `"model": "opus"` keeps `opus`.

When the file already contains every default, it is not rewritten, so the
bytes stay as they are. Running `init` again therefore changes nothing. A file
that is not a JSON object is refused when the plan is made, before anything
changes, and it is never overwritten.

The merge never removes anything. Conditor therefore cannot take back a
default that a later version drops. Removing an obsolete entry is a
repository decision.

## Permission rules are not a security boundary

Repository permission rules do not apply in multi-repository cloud
sessions (see the Claude Code settings documentation,
<https://code.claude.com/docs/en/settings>). In such a session, the
`.claude/settings.json` of a governed repository is not what decides what the
agent may read. The read denies above keep
agents away from noise and accidental secret reads in ordinary single-repository
sessions. They do not protect secrets. Keep secrets out of the repository and
out of the session environment, and check which settings actually apply in the
session you run.
