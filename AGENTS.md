# InnoEngine agent instructions

Architecture, responsibility, dependency direction, low coupling and resource ownership take priority over convenience. Reuse Core IO, Events, Identity and Serialization. Do not introduce parallel managers, test backdoors, retired compatibility layers or implicit fallbacks. Source comments, public XML, active documentation and AI workflow guidance use English. Preserve historical evidence and legal text.

## Start a task

1. Confirm the branch, workspace changes, owner, behavioral scope and finite acceptance. Protect other sessions. Adjacent repositories are read-only unless explicitly authorized; InnoEngine.Docs owns product documentation.
2. Run `dotnet run --project tools/Inno.Tooling.Cli -- rules select --paths <repository-relative paths>` from the engine root. Absolute paths are also accepted. Add work tags with `--tags` or explicit rule files with `--rules`; each rule file declares its own paths and tags. Documentation rules require `--docs-root <explicit-checkout>`; the command never guesses or downloads their authority. Do not depend on a client discovering nested instructions.
3. Read every listed rule file completely; never truncate or skip requirements. A rule file has a 16 KiB limit and root instructions an 8 KiB hard limit. Use `new-boundary` for new boundaries. Select `delivery` before naming a work branch and for other [delivery work](.agents/rulebook/delivery.md).
4. When documentation is needed, select an explicit Docs snapshot. Build `docs index --docs-root <checkout>` prepares it; `docs search/read/symbol` query the published snapshot. Reuse loaded rules and documentation while their identities and scope remain unchanged. Refresh after relevant edits. Never guess sibling paths, silently compile during a query or require a Docs candidate for an ordinary engine task.

## Task workflows

- [inno-change](.agents/skills/inno-change/SKILL.md): owners, behavior, applicable rules and bounded scope.
- [inno-verify](.agents/skills/inno-verify/SKILL.md): unified validation, failures and evidence identities.
- [inno-api-docs](.agents/skills/inno-api-docs/SKILL.md): actual symbols, use contracts, project documentation and examples.
- [inno-delivery](.agents/skills/inno-delivery/SKILL.md): semantic review, accurate acceptance and delivery.
- [inno-editor-cli](.agents/skills/inno-editor-cli/SKILL.md): Editor actions and queries through the attached CLI.

Skills describe workflows; they do not replace rules or maintain test lists. Default to one implementer per owner. Parallel work needs independent file responsibility, workspaces and output ownership. Do not duplicate repository scans, builds or acceptance across agents.

## Authority and completion

- [InnoEngine.Docs](https://github.com/Wolfiora/InnoEngine.Docs) owns Manual, tutorials and authored API prose. The engine owns C# declarations, XML, actual script projection and query tooling. API changes maintain XML here; master exports flow to Docs `draft`. Manual changes use a Docs branch based on `draft`. No paired engine/Docs PR metadata is required.
- Engine API includes public and externally usable protected C# contracts only from `src/` and `build/`, excluding declared tests and fixtures. All other roots are outside Engine API. Scripting uses actual projections and declared Scope. Platform implementation guides are excluded; shared capability limits and engine functional acceptance remain required. API prose is XML-managed unless its individual type/member has a nonempty author name in `source` other than `xml`; declarations follow source facts. Editorial gaps warn without blocking. Only a human `draft` to `main` release merge may publish the site.
- The [rulebook](.agents/rulebook/README.md) owns development requirements as plain Markdown; rules change through a pull request that a human merges. Human contributors use the same rules through [CONTRIBUTING](CONTRIBUTING.md).
- [Records](.agents/records/README.md) hold necessary plans, lasting decisions and acceptance. A handoff retains scope, decisions, input identity, valid evidence, blockers and next action. Do not load historical records by default.
- Complete all applicable behavior, callers, references, XML, documentation and validation in the approved task. Record unrelated improvements separately. Required regression, contract and tooling tests may change; unrelated rewrites, weaker assertions, reflection bypasses and test-only production visibility remain prohibited.
- Keep tests to minimum functional acceptance: verify observable contracts without coupling to implementation details.
- Evidence must match current inputs. Missing, skipped or unavailable checks are not passes. Commits, pushes, report edits and session recovery do not by themselves invalidate evidence. Reconcile the approved plan and report unfinished acceptance and external blockers accurately; continue actionable work.
- Reuse stable build directories by workspace, configuration and target; keep logs separate. Clean only owned temporary artifacts through the existing lease, registry and retirement protocols. Protect other sessions, active readers, useful caches and first failures. Remote delivery follows user authorization and delivery rules.

Documentation CI uses incremental draft checks and complete release-candidate checks. API export preflight and owner/context reuse are independent of engine functional acceptance. Read the Docs README for current event and artifact boundaries.
