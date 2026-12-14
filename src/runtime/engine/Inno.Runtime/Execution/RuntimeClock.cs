using System;
using System.IO;
using Inno.Core.Execution;
using Inno.Runtime.Contracts;

namespace Inno.Runtime;

internal sealed class RuntimeClock
{
    internal static RuntimeClock current => ExecutionBindingManager.instance.Resolve<BindingKey, RuntimeClock>();

    internal float time { get; private set; }

    internal float deltaTime { get; private set; }

    internal float unscaledTime { get; private set; }

    internal float unscaledDeltaTime { get; private set; }

    internal float fixedTime { get; private set; }

    internal float fixedDeltaTime { get; private set; }

    internal float timeScale { get; private set; } = 1f;

    internal bool isPaused { get; private set; }

    internal long frameCount { get; private set; }

    internal long fixedStepCount { get; private set; }

    internal IDisposable EnterScope() => ExecutionBindingManager.instance.Enter<BindingKey, RuntimeClock>(this);

    internal void WriteState(BinaryWriter writer)
    {
        writer.Write(time);
        writer.Write(deltaTime);
        writer.Write(unscaledTime);
        writer.Write(unscaledDeltaTime);
        writer.Write(fixedTime);
        writer.Write(fixedDeltaTime);
        writer.Write(timeScale);
        writer.Write(isPaused);
        writer.Write(frameCount);
        writer.Write(fixedStepCount);
    }

    internal void RestoreState(BinaryReader reader)
    {
        float time = ReadDuration(reader);
        float deltaTime = ReadDuration(reader);
        float unscaledTime = ReadDuration(reader);
        float unscaledDeltaTime = ReadDuration(reader);
        float fixedTime = ReadDuration(reader);
        float fixedDeltaTime = ReadDuration(reader);
        float timeScale = ReadDuration(reader);
        byte paused = reader.ReadByte();
        long frameCount = reader.ReadInt64();
        long fixedStepCount = reader.ReadInt64();
        if (paused > 1 || frameCount < 0 || fixedStepCount < 0)
        {
            throw new InvalidDataException("The session clock checkpoint has invalid counters or pause state.");
        }
        this.time = time;
        this.deltaTime = deltaTime;
        this.unscaledTime = unscaledTime;
        this.unscaledDeltaTime = unscaledDeltaTime;
        this.fixedTime = fixedTime;
        this.fixedDeltaTime = fixedDeltaTime;
        this.timeScale = timeScale;
        isPaused = paused == 1;
        this.frameCount = frameCount;
        this.fixedStepCount = fixedStepCount;
    }

    internal RuntimeFrame Update(float unscaledDeltaTime)
    {
        this.unscaledDeltaTime = unscaledDeltaTime;
        unscaledTime += unscaledDeltaTime;
        deltaTime = isPaused ? 0f : unscaledDeltaTime * timeScale;
        time += deltaTime;
        var frame = new RuntimeFrame(frameCount, time, unscaledTime, deltaTime, unscaledDeltaTime, timeScale, isPaused);
        frameCount++;
        return frame;
    }

    internal RuntimeFixedFrame BeginFixedStep(float fixedDeltaTime)
    {
        this.fixedDeltaTime = fixedDeltaTime;
        fixedTime += fixedDeltaTime;
        var frame = new RuntimeFixedFrame(fixedStepCount, fixedTime, fixedDeltaTime);
        fixedStepCount++;
        return frame;
    }

    internal void SetTimeScale(float value)
    {
        if (!float.IsFinite(value) || value < 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(value), "Time scale must be finite and non-negative.");
        }
        timeScale = value;
    }

    internal void SetPaused(bool value) => isPaused = value;

    private static float ReadDuration(BinaryReader reader)
    {
        float value = reader.ReadSingle();
        return float.IsFinite(value) && value >= 0f
               ? value
               : throw new InvalidDataException("The session clock checkpoint has an invalid duration or scale.");
    }

    private sealed class BindingKey;
}
