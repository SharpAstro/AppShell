# PILOT.md

What a plane can and cannot do in this repo. The node quotes this page whole into the planner, worker and reviewer
briefs, so it stays short. There is no `CLAUDE.md` here: `README.md` says what each type does and why it is built that
way, so read its section on the type you change. This page holds only what a flight needs to plan, build, check and land.

## Flight code

This repo's flights are coded `APP` and the issue number: the flight on issue 16 is `APP16`, on branch `flight/app16`.
A further flight on the same issue takes a letter, a to e (`APP16a`).

## What a plane can and cannot do

- A plane is a git worktree at `<repo>/.claude/worktrees/<code>` on `flight/<code>`. Work and commit only there. Do not
  push, open a PR or merge; the controller lands the flight. Leave nothing uncommitted, and put scratch output
  outside the plane.
- AppShell has no sibling dependencies, so a plane builds everything it needs. Its consumers (`SdlVulkan.Renderer`,
  `Console.Lib`, `tianwen`, `pilot`, the `FC.SDK` viewer, `chess`) cannot be built from a plane: a change's effect on one
  is named in the leg's report, not checked. A change a consumer must make is its own flight in that repo:
  `pilot follow-up <owner/name> --title ...`, never `gh issue create`.
- **The code talks to the person's own desktop.** Only the `Integration` tests may touch it (the credential store, a
  hidden window); they use a fresh name and remove what they wrote. CI leaves them out, so a leg that changes that code
  runs them itself, on Windows, and says so. Nothing else a leg runs writes the real registry, Start menu, credential
  store or notification centre, and `samples/ToastSample` is never run from a plane: its toasts are the owner's to see.
- Most of it is Windows only and CI runs on Linux, so a Windows path is tested only by the plane. Keep the decision
  (what to call, what to fall back to, what to report) in a part a test reaches without the system, and say in the
  report which paths ran on Windows here and what only a person at the desktop can confirm.
- Never wait with a job that sleeps or polls: use `pilot leg wait --for-file <path>` and end the turn. Long builds
  and test runs go through `pilot run -- <command>`. The machine is shared, so a job may wait its turn first.

## Build and check

Always `-c Release`, as CI does. Run from the repo root.

```bash
dotnet build src/SharpAstro.AppShell.Tests -c Release
dotnet test src/SharpAstro.AppShell.Tests -c Release --no-build --filter "Category!=Integration"
dotnet build samples/ToastSample -c Release -p:WarningsNotAsErrors=NU1507
```

- CI builds the whole of `AppShell.slnx`, the sample included, so a change to the public API compiles the sample too.
  The sample treats warnings as errors, and on a machine with a second NuGet source its restore stops with NU1507, which
  is about that machine and not the change; the switch above lets it through.
- Tests are xunit.v3 with Shouldly on the VSTest runner. To narrow, keep the category in the filter:
  `--filter "Category!=Integration&FullyQualifiedName~InstanceGate"`.
- AOT and trimming must stay clean: no reflection, and native calls through `LibraryImport` (source-generated
  marshalling), never `DllImport`. WinRT is called by vtable, with no CsWinRT and no `-windows` target framework.
- The one dependency is `Microsoft.Extensions.Logging.Abstractions`. The library stays free of SDL and of every UI
  library: anything that touches a window's event loop belongs in `SdlVulkan.Renderer`.
- Nothing throws for what the system refuses: a call returns a status and a reason that names it. Only a wrong
  argument throws. Off Windows a Windows-only call does nothing and says so.

## Compatibility and release

- **Merging to `main` publishes** `SharpAstro.AppShell` to nuget.org. There is no preview package here, so a consumer
  waits for the release.
- Consumers compile against the published package, so a binary break is a real break even when every caller still
  compiles.
- A flight that adds API bumps `VersionMajorMinor` in the root `Directory.Build.props` (additive is a minor, a break is
  a major), adds to the `## Major.Minor` section of `CHANGELOG.md` and describes the type in `README.md`, in the same
  commit. Nothing derived from that number is hand-edited. Package versions live in `Directory.Packages.props`, never
  in a `.csproj`.

## How a flight merges

- main has no merge queue, but its ruleset requires **linear history** and refuses force pushes, so a PR lands by
  squash or rebase, never as a merge commit. Take main by a merge (`git fetch origin`, `git merge origin/main`), never
  a rebase, and never push with `--force`. A merge that resolved a conflict cannot be rebased onto main; say so in the
  leg's report, so the PR lands squashed.
- Keep a flight's commits few and each one whole.

## Writing

No em-dashes, and no `--` in their place: a full stop, a comma, a semicolon or parentheses. This holds for prose,
comments and commit messages. Keep existing comments unless they are outdated or wrong.
