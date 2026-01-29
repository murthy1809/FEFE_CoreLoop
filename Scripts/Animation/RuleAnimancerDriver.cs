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
    private readonly Dictionary<AnimLayer, AnimancerState> _lockedState = new Dictionary < AnimLayer, AnimancerState>();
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

        // 1) Maintain locks (if locked animation still playing, skip lower layers).
        if (IsLayerLocked(AnimLayer.Attack))
        {
            // Allow queueing next combo step while current attack is locked/playing
            if (ctx.CombatMode && ctx.snapshot.primaryDown &&
                _combo.currentState != null && _combo.currentState.IsPlaying &&
                IsWithinBufferWindow(_combo.currentState, _combo.queueWindow))
            {
                _combo.queuedNext = true;
                _combo.queueFromTime = Time.time;
            }
            Debug.Log($"Queued next combo at t={_combo.currentState.Time:F2}, remaining={(_combo.currentState.Length - _combo.currentState.Time):F2}");

            MaintainCombo(ctx);
            return;
        }

        if (IsLayerLocked(AnimLayer.Action)) { return; }

        // 2) Evaluate rules per layer: Attack > Action > Base (priority)
        // Attack layer can also come from Combo system.
        if (TryPlayComboAttack(ctx)) return;

        if (TryPlayBestRule(ctx, AnimLayer.Attack)) return;
        if (TryPlayBestRule(ctx, AnimLayer.Action)) return;
        TryPlayBestRule(ctx, AnimLayer.Base);

        // 3) Reset action id when not in action lock (optional behavior)
        if (_actionId != 0 && !IsLayerLocked(AnimLayer.Action))
            _actionId = 0;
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
        public float queueWindow; // seconds
        public float queueFromTime; // time when queued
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

        public void OnAttackEnded()
        {
            currentState = null;
        }
    }

    /// <summary>
    /// Example trigger: Light combo is "PrimaryDown while CombatMode".
    /// You can replace/extend triggers purely through rules later (advanced),
    /// but this combo runner is stable and multiplayer-friendly.
    /// </summary>
    private bool TryPlayComboAttack(AnimationContext ctx)
    {
        if (!ctx.CombatMode) return false;

        // Tap to attack
        if (!ctx.snapshot.primaryDown)
            return false;

        // Decide which combo profile to use
        // LeftShift => "Heavy" combo, otherwise "Light"
        string comboName = ctx.Modified ? "SwordHeavy" : "SwordLight";

        // If currently in a combo step, only queue if we're within the buffer window
        if (_combo.currentState != null && _combo.currentState.IsPlaying)
        {
            if (IsWithinBufferWindow(_combo.currentState, _combo.queueWindow))
            {
                _combo.queuedNext = true;
                _combo.queueFromTime = Time.time;
            }

            // We handled the input either way (don’t start a new combo mid-swing).
            return true;
        }

        // Not currently attacking => start a new combo
        return StartCombo(ctx, comboName);
    }


    private bool StartCombo(AnimationContext ctx, string comboName)
    {
        var profile = FindCombo(comboName);
        Debug.Log($"StartCombo name={comboName} found={(profile != null)} steps={(profile != null ? profile.steps.Count : 0)}");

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
        if (index < 0 || index >= profile.steps.Count) { _combo.Reset(); return false; }
        _combo.stepIndex = index; // ✅ IMPORTANT
        var step = profile.steps[index];
        if (!animationSet.TryGet(step.animationKey, out var transition) || transition == null || transition.Clip == null)
        {
            _combo.Reset();
            return false;
        }
       // Debug.Log($"PlayStep key={step.animationKey} hasKey={animationSet.TryGet(step.animationKey, out var t)} clip={(t != null && t.Clip != null ? t.Clip.name : "NULL")}");

        var state = _animancer.Play(transition, attackFade);
        state.Time = 0;
        //Debug.Log($"Played {step.animationKey} looping={state.IsLooping}");


        _combo.currentState = state;
        _combo.queueWindow = step.bufferWindow;
        _combo.queuedNext = false;

        // Lock attack layer until end
        LockLayerUntilEnd(AnimLayer.Attack, state);

        // When close to end, if queued, advance
        //state.Events.OnTimeNormalized(1f, () =>
        //{
        //    // End reached; lock handler will clear. Next step will start from MaintainCombo.
        //});

        return true;
    }

    private void MaintainCombo(AnimationContext ctx)
    {
        if (_combo.currentState == null) return;

        // If player tapped during attack, we allow queueing near end:
        if (_combo.queuedNext)
        {
            // If we're within the buffer window of the end, we will start next as soon as current ends.
            // This is handled by OnEnd -> combo.OnAttackEnded, then LateUpdate continues normally.
        }

        // When attack ended, if queuedNext, play next step immediately
        if (_combo.currentState != null && !_combo.currentState.IsPlaying && _combo.currentState.NormalizedTime >= 1f)
        {
            var profile = FindCombo(_combo.activeComboName);
            if (profile == null) { _combo.Reset(); return; }

            if (_combo.queuedNext)
            {
                int next = _combo.stepIndex + 1;
                if (next < profile.steps.Count)
                {
                    _combo.stepIndex = next;
                    PlayComboStep(profile, next);
                }
                else
                {
                    _combo.Reset();
                }
            }
            else
            {
                _combo.Reset();
            }
        }
    }

    private bool IsWithinBufferWindow(AnimancerState state, float bufferWindowSeconds)
    {
        if (state == null || state.Clip == null) return false;

        float length = state.Length; // seconds (Animancer)
        if (length <= 0f) return false;

        float timeRemaining = length - state.Time; // seconds remaining
        return timeRemaining <= bufferWindowSeconds;
    }

}
