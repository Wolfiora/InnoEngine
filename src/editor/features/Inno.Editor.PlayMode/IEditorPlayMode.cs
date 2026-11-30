using System;
using Inno.Core.Logging;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Controls the editor's isolated game-simulation session.
/// </summary>
public interface IEditorPlayMode
{
    /// <summary>
    /// Gets the current Play Mode transition state.
    /// </summary>
    EditorPlayModeState state { get; }

    /// <summary>
    /// Gets whether isolated runtime scenes are actively simulating.
    /// </summary>
    bool isPlaying { get; }

    /// <summary>
    /// Gets whether the playing session holds its frames until it is resumed or stepped.
    /// </summary>
    bool isPaused { get; }

    /// <summary>
    /// Gets the number of frames simulated by the active Play session.
    /// </summary>
    long frameCount { get; }

    /// <summary>
    /// Gets the most recent transition or simulation failure, or <see langword="null"/> when no failure is active.
    /// </summary>
    string? lastFailure { get; }

    /// <summary>
    /// Gets the active isolated runtime log session, or <see cref="LogSessionID.none"/> outside a Play Mode request.
    /// </summary>
    LogSessionID activeSessionID { get; }

    /// <summary>
    /// Subscribes to committed state transitions through the Core event lifetime.
    /// </summary>
    /// <param name="listener">
    /// The observer invoked synchronously after a transition.
    /// </param>
    /// <returns>
    /// An independently disposable subscription; dispose it before retiring the observer.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The listener is null.
    /// </exception>
    IDisposable ListenStateChanges(Action<EditorPlayModeState> listener);

    /// <summary>
    /// Requests entry after the active script generation becomes ready.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when a new entry request was accepted.
    /// </returns>
    bool EnterPlayMode();

    /// <summary>
    /// Requests disposal of the active runtime session or dismisses a failed transition.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when entry was cancelled or a new exit request was accepted.
    /// </returns>
    bool ExitPlayMode();

    /// <summary>
    /// Holds the frames of the playing session until it is resumed or stepped.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when a running session was paused.
    /// </returns>
    bool Pause();

    /// <summary>
    /// Resumes frame simulation of a paused session.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when a paused session was resumed.
    /// </returns>
    bool Resume();

    /// <summary>
    /// Simulates frames of a paused session with the session's fixed delta time.
    /// </summary>
    /// <param name="frames">
    /// The positive number of frames to simulate.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the session remained playing after every requested frame.
    /// </returns>
    bool Step(int frames);
}
