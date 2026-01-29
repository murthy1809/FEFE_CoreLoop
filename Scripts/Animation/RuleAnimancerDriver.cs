using System.Collections.Generic;
using UnityEngine;
using Animancer;

[DefaultExecutionOrder(50)]
[RequireComponent(typeof(AnimancerComponent))]
public class RuleAnimancerDriver : MonoBehaviour
{
    [Header("Assets")]
    [SerializeField] private AnimationSetBase animationSet;
    [SerializeField] private AnimationRuleSet ruleSet;

    [Header("Wiring (optional if auto-found)")]
    [SerializeField] private ThirdPersonController tps;
    [SerializeField] private InputController input;

    [Header("Fades")]
    [SerializeField] private float baseFade = 0.12f;
    [SerializeField] private float actionFade = 0.08f;
    [SerializeField] private float attackFade = 0.05f;

    private AnimancerComponent _animancer;

    // Layer locks (don’t let locomotion override action/attack).
    private readonly Dictionary<AnimLayer, AnimancerState> _lockedState = new Dictionary<AnimLayer, AnimancerState>();
    private readonly Dictionary<AnimLayer, bool> _isLocked = new Dictionary<AnimLayer, bool>();

    // Combo buffering
    private ComboRuntime _combo;

    // Action runtime (set by external interaction system)
    private int _actionId;
    private bool _actionStartEdge;

    private void Awake()
    {
        _animancer = GetComponent<AnimancerComponent>();
        if (tps == null) tps = GetComponentInParent<ThirdPersonController>();
        if (input == null) input = GetComponentInParent<InputController>();

        _combo = new ComboRuntime();
    }

    /// <summary>
    /// Call this from your interaction code when you start an action like chest/ballista.
    /// Example: driver.StartAction(1) // chest
    /// </summary>
    public void StartAction(int actionId)
    {
        _actionId = actionId;
        _actionStartEdge = true; // one-frame edge
    }

    private void LateUpdate()
    {
        if (_animancer == null || animationSet == null || ruleSet == null || tps == null || input == null)
            return;

        // Dev hotkey (optional) – keep it if you want
        if (Input.GetKeyDown(KeyCode.P))
        {
            if (animationSet.TryGet("Attack/Light1", out var t))
                _animancer.Play(t, 0.05f);
        }

        // Build context
        var ctx = new AnimationContext
        {
            tps = tps,
            input = input,
            snapshot = input.Snapshot,
            ActionId = _actionId,
            ActionStart = _actionStartEdge,
        };
        _actionStartEdge = false;

        // Always maintain combo end/cleanup (safe)
        MaintainCombo(ctx);

        // If attack is currently locked/playing:
        // - allow queueing the next step
        // - do NOT run other rules (prevents locomotion/action stomping attack)
        if (IsLayerLocked(AnimLayer.Attack))
        {
            QueueNextComboIfRequested(ctx);
            return;
        }

        // Action lock blocks everything below it (your original behavior)
        if (IsLayerLocked(AnimLayer.Action))
            return;

        // Evaluate rules per layer: Attack > Action > Base (priority)
        // Attack layer can also come from Combo system.
        if (TryPlayComboAttack(ctx)) return;

        if (TryPlayBestRule(ctx, AnimLayer.Attack)) return;
        if (TryPlayBestRule(ctx, AnimLayer.Action)) return;
        TryPlayBestRule(ctx, AnimLayer.Base);

        // Reset action id when not in action lock (optional behavior)
        if (_actionId != 0 && !IsLayerLocked(AnimLayer.Action))
            _actionId = 0;
    }

    private void QueueNextComboIfRequested(AnimationContext ctx)
    {
        // Only queue if we are currently in a combo step that is playing
        if (_combo.currentState == null || !_combo.currentState.IsPlaying)
            return;

        // Player must tap primary to queue next
        if (!ctx.snapshot.primaryDown)
            return;

        // Only queue within the buffer window near the end
        if (!IsWithinBufferWindow(_combo.currentState, _combo.queueWindow))
            return;

        _combo.queuedNext = true;
        _combo.queueFromTime = Time.time;

#if UNITY_EDITOR
        float remaining = _combo.currentState.Length - _combo.currentState.Time;
        Debug.Log($"[Combo] queuedNext at t={_combo.currentState.Time:F2}, remaining={remaining:F2}, window={_combo.queueWindow:F2}");
#endif
    }

    private bool TryPlayBestRule(AnimationContext ctx, AnimLayer layer)
    {
        AnimationRule best = null;
        int bestPriority = int.MinValue;

        var rules = ruleSet.rules;
        for (int i = 0; i < rules.Count; i++)
        {
            var r = rules[i];
            if (r == null) continue;
            if (r.layer != layer) continue;

            if (!MatchesAll(ctx, r)) continue;

            if (r.priority > bestPriority)
            {
                bestPriority = r.priority;
                best = r;
            }
        }

        if (best == null) return false;

        if (!animationSet.TryGet(best.animationKey, out var transition) || transition == null || transition.Clip == null)
            return false;

        // If layer is locked, ignore (safety).
        if (IsLayerLocked(layer)) return true;

        // If not allowed to interrupt and something is already playing "in that layer conceptually",
        // we keep this simple: just don't restart same clip.
        if (IsPlayingClip(transition.Clip)) return true;

        var fade = layer == AnimLayer.Attack ? attackFade : layer == AnimLayer.Action ? actionFade : baseFade;
        var state = _animancer.Play(transition, fade);

        // Lock if needed
        if (best.lockUntilEnd)
            LockLayerUntilEnd(layer, state);

        return true;
    }

    private bool MatchesAll(AnimationContext ctx, AnimationRule rule)
    {
        var list = rule.all;
        for (int i = 0; i < list.Count; i++)
        {
            if (!ConditionMatches(ctx, list[i]))
                return false;
        }
        return true;
    }

    private bool ConditionMatches(AnimationContext ctx, RuleCondition c)
    {
        if (c.useBool)
        {
            bool val = c.boolParam switch
            {
                BoolParam.Moving => ctx.Moving,
                BoolParam.CombatMode => ctx.CombatMode,
                BoolParam.Modified => ctx.Modified,
                BoolParam.SecondaryHeld => ctx.SecondaryHeld,
                BoolParam.HoverMode => ctx.HoverMode,
                BoolParam.Grounded => ctx.Grounded,
                BoolParam.FreeFall => ctx.FreeFall,
                BoolParam.Sheathing => ctx.Sheathing,
                _ => false
            };

            if (val != c.boolValue) return false;
        }

        if (c.useInput)
        {
            bool ok = c.input switch
            {
                InputEdge.PrimaryDown => TriggerOk(ctx, c.triggerMode, ctx.snapshot.primaryDown, ctx.snapshot.primaryHeld, ctx.snapshot.primaryUp),
                InputEdge.JumpDown => TriggerOk(ctx, c.triggerMode, ctx.snapshot.jumpDown, ctx.snapshot.jumpHeld, false),
                InputEdge.ActionHeld => TriggerOk(ctx, c.triggerMode, ctx.snapshot.actionHeld, ctx.snapshot.actionHeld, false),
                _ => false
            };

            if (!ok) return false;
        }

        if (c.useDirection)
        {
            if (c.direction == Direction4.Any) return true;

            var d = ctx.DirString;
            if (c.direction == Direction4.W && d != "W") return false;
            if (c.direction == Direction4.A && d != "A") return false;
            if (c.direction == Direction4.S && d != "S") return false;
            if (c.direction == Direction4.D && d != "D") return false;
        }

        if (c.useActionId)
        {
            if (ctx.ActionId != c.actionIdEquals) return false;
        }

        return true;
    }

    private bool TriggerOk(AnimationContext ctx, TriggerMode mode, bool down, bool held, bool up)
    {
        return mode switch
        {
            TriggerMode.None => true,
            TriggerMode.Down => down,
            TriggerMode.Held => held,
            TriggerMode.Up => up,
            _ => false
        };
    }

    private bool IsPlayingClip(AnimationClip clip)
    {
        var current = _animancer.States.Current;
        return current != null && current.Clip == clip;
    }

    private void LockLayerUntilEnd(AnimLayer layer, AnimancerState state)
    {
        _isLocked[layer] = true;
        _lockedState[layer] = state;

        // NOTE: This overwrites existing OnEnd (fine here because we own this state).
        state.Events.OnEnd = () =>
        {
            _isLocked[layer] = false;
            _lockedState[layer] = null;

            if (layer == AnimLayer.Action)
            {
                input.isSheating = false;
                return;
            }

            if (layer == AnimLayer.Attack)
            {
                // Advance combo if queued, else reset.
                var profile = FindCombo(_combo.activeComboName);

                if (_combo.queuedNext && profile != null)
                {
                    int next = _combo.stepIndex + 1;
                    if (next < profile.steps.Count)
                    {
                        _combo.stepIndex = next;
                        PlayComboStep(profile, next);
                        return;
                    }
                }

                _combo.Reset();
            }
        };
    }

    private bool IsLayerLocked(AnimLayer layer)
    {
        if (!_isLocked.TryGetValue(layer, out var locked) || !locked)
            return false;

        if (_lockedState.TryGetValue(layer, out var state) && state != null)
        {
            // If it's still playing, keep locked.
            if (state.IsPlaying)
                return true;
        }

        // Not playing anymore -> unlock.
        _isLocked[layer] = false;
        _lockedState[layer] = null;
        return false;
    }

    // =========================
    // Combo system (data-driven)
    // =========================

    [System.Serializable]
    private class ComboRuntime
    {
        public string activeComboName;
        public int stepIndex;
        public bool queuedNext;
        public float queueWindow;     // seconds
        public float queueFromTime;   // time when queued
        public AnimancerState currentState;

        public void Reset()
        {
            activeComboName = null;
            stepIndex = 0;
            queuedNext = false;
            queueWindow = 0;
            queueFromTime = 0;
            currentState = null;
        }
    }

    /// <summary>
    /// Trigger: PrimaryDown while CombatMode.
    /// Shift (ctx.Modified) chooses heavy vs light combo profile.
    /// </summary>
    private bool TryPlayComboAttack(AnimationContext ctx)
    {
        if (!ctx.CombatMode) return false;

        // Tap to attack
        if (!ctx.snapshot.primaryDown)
            return false;

        string comboName = ctx.Modified ? "SwordHeavy" : "SwordLight";

        // If already attacking, just queue (handled elsewhere while locked)
        if (_combo.currentState != null && _combo.currentState.IsPlaying)
            return true;

        return StartCombo(ctx, comboName);
    }

    private bool StartCombo(AnimationContext ctx, string comboName)
    {
        var profile = FindCombo(comboName);
#if UNITY_EDITOR
        Debug.Log($"[Combo] StartCombo name={comboName} found={(profile != null)} steps={(profile != null ? profile.steps.Count : 0)}");
#endif
        if (profile == null || profile.steps.Count == 0) return false;

        _combo.activeComboName = comboName;
        _combo.stepIndex = 0;
        _combo.queuedNext = false;

        return PlayComboStep(profile, 0);
    }

    private ComboProfile FindCombo(string name)
    {
        var combos = ruleSet.combos;
        for (int i = 0; i < combos.Count; i++)
            if (combos[i] != null && combos[i].name == name)
                return combos[i];

        return null;
    }

    private bool PlayComboStep(ComboProfile profile, int index)
    {
        if (profile == null || index < 0 || index >= profile.steps.Count)
        {
            _combo.Reset();
            return false;
        }

        _combo.stepIndex = index;

        var step = profile.steps[index];

        if (!animationSet.TryGet(step.animationKey, out var transition) || transition == null || transition.Clip == null)
        {
            Debug.LogError($"[Combo] Missing key in AnimationSet: '{step.animationKey}'");
            _combo.Reset();
            return false;
        }

        var state = _animancer.Play(transition, attackFade);
        state.Time = 0;

        _combo.currentState = state;
        _combo.queueWindow = Mathf.Max(0f, step.bufferWindow);
        _combo.queuedNext = false;

        // Lock attack layer until end (OnEnd will advance if queued)
        LockLayerUntilEnd(AnimLayer.Attack, state);

        return true;
    }

    private void MaintainCombo(AnimationContext ctx)
    {
        // Keep runtime currentState in sync (optional but harmless)
        if (_combo.currentState != null && !_combo.currentState.IsPlaying)
        {
            // If it stopped but never hit OnEnd for some reason, clear.
            // (OnEnd is the primary mechanism.)
        }
    }

    private bool IsWithinBufferWindow(AnimancerState state, float bufferWindowSeconds)
    {
        if (state == null || state.Clip == null) return false;

        float length = state.Length; // seconds
        if (length <= 0f) return false;

        float timeRemaining = length - state.Time;
        return timeRemaining <= bufferWindowSeconds;
    }
}
