<p align="center">
  <img src="assets/branding/logo.svg" width="184" alt="InnoEngine logo" />
</p>

<h1 align="center">InnoEngine</h1>

<p align="center"><strong>A C# game engine with a minimal core and a plugin-oriented design.</strong></p>

<p align="center">
  <a href="https://github.com/Wolfiora/InnoEngine.Docs/tree/main/content/en/getting-started">Getting started</a>
  &nbsp;·&nbsp;
  <a href="https://github.com/Wolfiora/InnoEngine.Docs/tree/main/content/en/manual">Manual</a>
  &nbsp;·&nbsp;
  <a href="https://github.com/Wolfiora/InnoEngine.Docs/tree/main/content/en/api">API reference</a>
  &nbsp;·&nbsp;
  <a href="https://github.com/Wolfiora/InnoEngine.Samples/tree/main/FlappyBird">FlappyBird sample</a>
</p>

![InnoEngine desktop Editor with the Shader Editor, File browser, and Inspector](assets/screenshots/editor.png)

## Built-in features

The [core](src/foundation/core) provides math, jobs, events, I/O and serialization. Plugins can add runtime features and Editor tools without changing the core.

| Feature | What you can do |
| --- | --- |
| [Scene/Object](src/content/scene) | Organize game objects in a hierarchy, edit transforms and reuse prefabs. |
| [Scripting](src/runtime/scripting) | Write C# behaviors and systems, hot reload scripts and test in an isolated Play process. |
| [Rendering](src/services/rendering) | Define render pipelines, create materials and edit shader graphs. |
| [Audio](src/services/audio) | Play, position and mix sounds. |
| [Animation](src/content/animation) | Bind animation clips to properties and control playback. |
| [Input](src/services/input) | Bind actions to the keyboard, mouse and gamepad. |
| [UI](src/services/ui) | Build HUDs with text, images and buttons, and preview UI documents in the Editor. |

## Extend InnoEngine

Attach a `GameBehavior` to an object or add a `GameSystem` to a scene. Use `RuntimeModule` for a service that lives across scenes in one session and `EditorModule` for tools that run in the Editor.

[Rendering2D](https://github.com/Wolfiora/InnoPlugin.Rendering2D) adds sprites and Canvas UI as a plugin. See [FlappyBird](https://github.com/Wolfiora/InnoEngine.Samples/tree/main/FlappyBird) for a game built with it.

[Build from source](https://github.com/Wolfiora/InnoEngine.Docs/tree/main/content/en/contributing) · [Architecture](https://github.com/Wolfiora/InnoEngine.Docs/tree/main/content/en/architecture) · [Contributing](CONTRIBUTING.md)

## License

The engine source is licensed under [Apache License 2.0](LICENSE). [Bundled fonts](assets/fonts/README.md#licenses) retain their respective licenses. The [logo and derived icon font](assets/branding/LICENSE.txt) have a separate license permitting use only with InnoEngine.
