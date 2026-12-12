using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Core.Mathematics;

namespace Inno.Input.Runtime;

internal sealed partial class InputActionEvaluator
{
    private readonly Dictionary<string, InputBindingProcessor> m_processors = new(StringComparer.Ordinal);
    private readonly Dictionary<(string deviceID, string controlID), string> m_claims = [];
    private readonly HashSet<KeyCode> m_keys = [];
    private readonly HashSet<MouseButton> m_buttons = [];
    private readonly Dictionary<RuntimeIdentity, Device> m_devices = [];
    private readonly Dictionary<string, InputActionState> m_states = new(StringComparer.Ordinal);
    private readonly List<InputActionEdge> m_edges = [];
    private readonly HashSet<string> m_diagnostics = new(StringComparer.Ordinal);
    private readonly HashSet<(string actionID, string bindingID)> m_failedBindings = [];
    private Map[] m_maps = [];

    internal void Install(InputActionProfile? profile)
    {
        profile?.Validate();
        m_maps = profile?.maps
                        .OrderByDescending(static map => map.priority)
                        .ThenBy(static map => map.id, StringComparer.Ordinal)
                        .Select(static map => new Map(map))
                        .ToArray() ?? [];
    }

    internal bool SetMapEnabled(
        string mapID,
        bool enabled
    ) {
        foreach (Map map in m_maps)
        {
            if (!string.Equals(map.id, mapID, StringComparison.Ordinal)) continue;
            map.enabled = enabled;
            return true;
        }
        return false;
    }

    internal bool RegisterProcessor(
        string id,
        InputBindingProcessor processor
    ) => m_processors.TryAdd(id, processor);

    internal void RemoveProcessor(string id) => m_processors.Remove(id);

    internal InputActionFrame Evaluate(
        InputSnapshot raw,
        InputDeliveryFrame? delivery
    ) {
        m_edges.Clear();
        m_diagnostics.Clear();
        m_failedBindings.Clear();
        foreach (string removed in m_states.Keys.Except(m_maps.SelectMany(static map => map.actions)
                                                              .Select(static action => action.id)).ToArray())
        {
            if (m_states.Remove(removed, out InputActionState previous) && previous.active)
            {
                m_edges.Add(new InputActionEdge(removed, false));
            }
        }
        foreach (string id in m_states.Keys)
        {
            m_states[id] = m_states[id] with { pressed = false, released = false };
        }

        // Apply changed map and processor configuration before consuming this frame's new transitions.
        EvaluateValues();
        for (int index = 0; index < raw.changes.Count; index++)
        {
            if (ApplyChange(raw.changes[index], delivery?.Consumed(index) == true)) EvaluateValues();
        }
        for (int index = 0; index < raw.deviceChanges.Count; index++)
        {
            if (ApplyDeviceChange(raw.deviceChanges[index], delivery?.ConsumedDevice(index) == true)) EvaluateValues();
        }

        DiagnoseUnresolvedBindings(raw);
        return new InputActionFrame(raw.frameIndex, m_states, m_edges, m_diagnostics.Order(StringComparer.Ordinal));
    }

    internal void Reset()
    {
        m_keys.Clear();
        m_buttons.Clear();
        foreach (Device device in m_devices.Values) device.controls.Clear();
    }

    internal void Retire()
    {
        Reset();
        m_devices.Clear();
        m_states.Clear();
        m_processors.Clear();
        m_maps = [];
    }

    private void EvaluateValues()
    {
        m_claims.Clear();
        KeyModifier modifiers = ReadModifiers();
        foreach (Map map in m_maps)
        {
            foreach (ActionDefinition action in map.actions)
            {
                Vector2 value = map.enabled ? Combine(map, action, modifiers) : Vector2.ZERO;
                InputActionState previous = m_states.GetValueOrDefault(action.id);
                bool active = value != Vector2.ZERO;
                bool changed = active != previous.active;
                if (changed) m_edges.Add(new InputActionEdge(action.id, active));
                m_states[action.id] = new InputActionState(
                    action.kind,
                    value,
                    previous.pressed || changed && active,
                    previous.released || changed && !active
                );
            }
        }
    }

    private Vector2 Combine(
        Map map,
        ActionDefinition action,
        KeyModifier modifiers
    ) {
        Vector2 value = Vector2.ZERO;
        foreach (Binding binding in action.bindings)
        {
            if ((modifiers & binding.description.modifiers) != binding.description.modifiers) continue;
            if (m_claims.TryGetValue(binding.control, out string? claimant) && claimant != map.id) continue;
            float scale = ApplyProcessor(action.id, binding, ReadControl(binding));
            Vector2 contribution = binding.description.direction * scale;
            if (action.kind != InputActionKind.Vector2) contribution.y = 0;

            if (action.kind == InputActionKind.Button)
            {
                if (Math.Abs(contribution.x) < 0.5f) continue;
                m_claims[binding.control] = map.id;
                value.x = 1;
            }
            else if (contribution != Vector2.ZERO)
            {
                m_claims[binding.control] = map.id;
                value += contribution;
            }
        }
        float length = value.Length();
        return length > 1f ? value / length : value;
    }

    private float ApplyProcessor(
        string actionID,
        Binding binding,
        float value
    ) {
        InputActionBinding description = binding.description;
        float rescaled = MathF.CopySign(
            MathF.Max(0, (MathF.Abs(value) - description.deadZone) / (1 - description.deadZone)),
            value
        );
        if (description.processorID.Length == 0 || rescaled == 0) return rescaled;
        if (!m_processors.TryGetValue(description.processorID, out InputBindingProcessor? processor)
            || m_failedBindings.Contains((actionID, description.id)))
        {
            return 0;
        }
        try
        {
            float result = processor(rescaled, description.processorConfig);
            if (!float.IsFinite(result))
            {
                throw new InvalidOperationException("The processor returned a non-finite result.");
            }
            return Math.Clamp(result, -1f, 1f);
        }
        catch (Exception exception)
        {
            m_failedBindings.Add((actionID, description.id));
            m_diagnostics.Add(
                $"Input action '{actionID}/{description.id}' processor '{description.processorID}': {exception.Message}"
            );
            return 0;
        }
    }

    private void DiagnoseUnresolvedBindings(InputSnapshot raw)
    {
        foreach (Map map in m_maps)
        {
            foreach (ActionDefinition action in map.actions)
            {
                foreach (Binding binding in action.bindings)
                {
                    InputActionBinding description = binding.description;
                    string prefix = $"Input binding '{map.id}/{action.id}/{description.id}'";
                    if (description.processorID.Length != 0 && !m_processors.ContainsKey(description.processorID))
                    {
                        m_diagnostics.Add($"{prefix} requires unavailable processor '{description.processorID}'.");
                    }
                    if (!binding.recognized)
                    {
                        m_diagnostics.Add($"{prefix} references unknown control '{description.deviceID}/{description.controlID}'.");
                    }
                    else if (description.deviceID.Length != 0 && binding.key is null && binding.button is null
                             && !raw.devices.Any(device => device.typeID == description.deviceID))
                    {
                        m_diagnostics.Add($"{prefix} has no connected '{description.deviceID}' device.");
                    }
                }
            }
        }
    }

    private sealed class Map(InputActionMap definition)
    {
        internal readonly ActionDefinition[] actions
            = definition.actions.Select(static action => new ActionDefinition(action)).ToArray();

        internal readonly string id = definition.id;
        internal bool enabled = definition.enabledByDefault;
    }

    private sealed class ActionDefinition(InputActionDefinition definition)
    {
        internal readonly Binding[] bindings = definition.bindings.Select(static binding => new Binding(binding)).ToArray();
        internal readonly string id = definition.id;
        internal readonly InputActionKind kind = definition.kind;
    }

    private sealed class Binding
    {
        internal readonly InputActionBinding description;
        internal readonly (string deviceID, string controlID) control;
        internal readonly KeyCode? key;
        internal readonly MouseButton? button;
        internal readonly bool recognized;

        internal Binding(InputActionBinding description)
        {
            this.description = description;
            control = (description.deviceID, description.controlID);
            recognized = description.deviceID switch
            {
                InputActionBinding.KEYBOARD_ID
                    => TryGetControl(description.controlID, out key) && key != KeyCode.Unknown,
                InputActionBinding.POINTER_ID
                    => TryGetControl(description.controlID, out button),
                Gamepad.TYPE_ID
                    => TryGetControl<GamepadControl>(description.controlID, out _),
                _ => true
            };
        }

        private static bool TryGetControl<T>(
            string id,
            out T? control
        ) where T : struct, Enum {
            if (Enum.TryParse(id, out T value) && string.Equals(Enum.GetName(value), id, StringComparison.Ordinal))
            {
                control = value;
                return true;
            }
            control = null;
            return false;
        }
    }
}
