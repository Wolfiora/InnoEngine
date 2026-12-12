<p align="center">
  <img src="assets/branding/logo.svg" width="184" alt="InnoEngine logo" />
</p>

<h1 align="center">InnoEngine</h1>

<p align="center"><strong>A plugin-oriented game engine and desktop editor built with C#.</strong></p>

<p align="center">
  <a href="https://github.com/Wolfiora/InnoEngine.Docs/tree/main/content/en/getting-started">Get started</a>
  &nbsp;·&nbsp;
  <a href="https://github.com/Wolfiora/InnoEngine.Samples">Samples</a>
  &nbsp;·&nbsp;
  <a href="https://github.com/Wolfiora/InnoEngine.Docs/tree/main/content/en">Documentation</a>
</p>

![InnoEngine desktop Editor with the Shader Editor, File browser, and Inspector](assets/screenshots/editor.png)

## Create a project

Use the desktop Editor to build scenes, edit assets and shader graphs, and run your project from the Game viewport. The getting-started guide covers host prerequisites, launching the Editor, and creating your first project. The Samples repository shows complete projects that use the asset, scene, and scripting workflows.

| If you want to… | Start here |
| --- | --- |
| Set up and launch the Editor | [Getting started](https://github.com/Wolfiora/InnoEngine.Docs/tree/main/content/en/getting-started) |
| Open an existing project | [Example projects](https://github.com/Wolfiora/InnoEngine.Samples) |
| Look up a workflow or API | [Manual and API documentation](https://github.com/Wolfiora/InnoEngine.Docs/tree/main/content/en) |
| Check tested platforms and known gaps | [Acceptance and limitations](.agents/records/acceptance/current.md) |

## Extend the engine

Game systems and Editor extensions share infrastructure for discovery, assets, scenes, scripting, and resource lifetimes. The desktop Editor uses Avalonia for its workspace. Runtime and Player use SDL for their windows and input. Platform products choose the backends that supply their rendering, audio, and other services.

- [Architecture](https://github.com/Wolfiora/InnoEngine.Docs/tree/main/content/en/architecture) explains module ownership and dependency direction.
- [Development setup](https://github.com/Wolfiora/InnoEngine.Docs/tree/main/content/en/contributing) covers builds, validation, and local documentation queries.
- [Contributing](CONTRIBUTING.md) covers repository workflows and development rules.

APIs and project data evolve together during active development. The acceptance records identify the revision and environment for verified behavior.

## API synchronization and documentation CI

After a human merge to `master`, the independent API workflow compares committed input membership and identities before starting SDK preparation or its Windows/macOS matrix. Matching trusted inputs produce `NoRelevantChanges`. Unknown relationships, new sources, imports and generator changes require actual project evaluation. Each owner/context reuses only matching immutable extraction payloads; the final package is always complete.

Identical API/XML/source-location facts do not change the Docs binding, merge branch ancestry, create a commit or push `draft`. Changed facts are imported atomically while preserving manual explanations. Engine functional, Native and product acceptance remain independent and unchanged.

Docs `draft` pushes and PRs into `draft` check affected pages and dependencies; they do not normally build the entire site. A human `draft → main` PR validates the complete merge candidate and creates one site artifact. After merge, main publishes that exact artifact when trusted publication inputs match; otherwise it validates once. See the [Docs workflow guide](https://github.com/Wolfiora/InnoEngine.Docs#what-ci-checks-and-why-jobs-can-be-skipped).

## License

The engine source is licensed under [Apache License 2.0](LICENSE). [Bundled fonts](assets/fonts/README.md#licenses) retain their respective licenses. The [logo and derived icon font](assets/branding/LICENSE.txt) have a separate license permitting use only with InnoEngine.
