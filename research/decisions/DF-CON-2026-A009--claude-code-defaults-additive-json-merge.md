---
id: DF-CON-2026-A009
title: Conditor distributes versioned Claude Code defaults through its managed-region mechanism, merging settings additively so local additions are never removed
status: accepted
version: 1.0.0
owners:
  - conditor
created: 2026-11-29
updated: 2026-11-29
research_area: scaffolding
decision_type: architecture
related_documents:
  - docs/claude-code-defaults.md
  - requirements/CONDITOR-REQUIREMENTS.md
tags: [decision, scaffolding, claude-code, managed-files, praxis-316]
confidence: high
provenance:
  contributions:
    EXE-20261129T090314406Z-5f3f62b9:
      operations: [created]
      at: 2026-11-29T09:08:17.000Z
      actor:
        kind: agent
        id: anthropic/claude-code
        provider: anthropic
        model: unknown
        runtime: claude-code
      reason: "Record the Claude Code defaults distribution and additive settings merge (Praxis #316)"
---

# Context

Praxis issue #316 asks that governed repositories receive Claude Code
defaults. These are a thin `CLAUDE.md` pointing to `AGENTS.md`, and
`.claude/settings.json` with `"model": "sonnet"` and read denies for secrets
and irrelevant generated output. Before this change, Conditor emitted
`.claude/settings.json` only for the `fsharp-limen-web` scaffold, as a seed
file. A seed is written once and then refused if it differs, so Conditor
could not add a default to a repository that already had settings.

Conditor already has one mechanism for partially managed files. It is
`EnsureManagedRegion`, used for `AGENTS.md`, `context/CURRENT-STATE.md` and
`.gitignore`. `Scaffolding.plan` treats those files as shared integration
surfaces, which are ensured on every `init`, including after the scaffold is
established. The installer owns only a bounded Conditor region and resolves
the file's current contents when it runs. JSON has no comments, so a marker
region cannot be used there.

# Decisions

1. **Reuse the managed-region mechanism.** `.claude/settings.json` is a
   shared integration surface in `Scaffolding.plan`. The planner routes it to
   `EnsureManagedRegion` (region id `claude-defaults-v1`). For a `.json` path,
   the installer's "region" is the set of defaults Conditor contributes, merged
   in. No new action kind was added.
2. **Minimal additive merge** (`ManagedJson.ensure`, which is pure):
   - a key only in the defaults is added;
   - two objects merge recursively;
   - two lists are unioned, with existing entries kept first in their order
     and missing defaults appended;
   - for any other pair, the existing value is kept.

   The merge therefore never removes or changes local content. An existing
   `model` wins over `sonnet`. A file that already contains every default is
   not rewritten. A file that is not a JSON object is refused at plan time.
3. **`CLAUDE.md` is a seed written only where none exists.** An existing
   one is never compared, so a repository's own entry point is not refused.
   It is checked before the "established scaffold" short-circuit, so an
   established repository that has no `CLAUDE.md` gains one on its next
   `init`.
4. **Versioned defaults.** `ClaudeDefaults.Version` (currently `1`) names the
   defaults. It appears in the region id and in the generated `CLAUDE.md`. A
   change to the defaults bumps it and amends this record.
5. **Deny scope.** The defaults deny reads of `.env` and `.env.*` (at the root
   and nested), `node_modules`, `bin`, `obj` and minified JS and CSS. They
   never deny CSV, JSONL, lockfiles, logs or generated requirements, which can
   be authoritative evidence.
6. **All scaffolds.** Both `fsharp-limen-web` and `fsharp-nuget-library`
   receive the defaults. The web scaffold keeps its allow-list, destructive
   denies and auto-mode rule, and its static settings contain every v1
   default (this is tested).
7. **Out of scope.** Skills distribution (`.claude/skills/`) is not
   included. Repositories without a scaffold are unchanged, because the
   scaffold is the only route through which Conditor writes repository files.

# Alternatives rejected

- **Replace or overwrite the settings file.** This would destroy local
  permissions and keys.
- **A three-way merge that tracks which entries Conditor added**, so that
  defaults could later be removed. It needs state in the lock, and the
  benefit is small. Removing an obsolete default stays a repository decision.
- **A new `EnsureJsonMerge` action.** It would duplicate the planner,
  installer and process-runner plumbing that already exists for
  partially managed files.

# Consequences

- On every `init`, settings gain any missing default and lose nothing.
  Running `init` again is byte-idempotent.
- A later version cannot take back a default through the merge.
- Permission rules are not a security boundary. Repository permission rules
  do not apply in multi-repository cloud sessions
  (<https://code.claude.com/docs/en/settings>), so the deny list only reduces
  noise and accidental secret reads. See `docs/claude-code-defaults.md`.

# Evidence

- `tests/Conditor.Tests/ClaudeConfigurationTests.fs` covers a fresh install,
  re-run idempotency, a pre-existing settings file with local model, keys,
  allows and denies, an existing `CLAUDE.md`, and refusal of an unmergeable
  file.
- `tests/Conditor.Tests/WebScaffoldTests.fs` checks that the web settings
  already carry every v1 default.
