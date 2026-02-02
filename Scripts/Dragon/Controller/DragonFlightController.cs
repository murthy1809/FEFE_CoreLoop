using UnityEngine;

/// <summary>
/// Dragon flight controller with 3 vertical modes:
/// - Hover (perfect): holds altitude unless Hover axis input is provided.
/// - Glide (hover OFF): auto-forward movement and builds speed while descending.
/// - Dive (hold V): steep, fast dive with limited pitch/yaw rates; camera can switch via IsDiving.
/// </summary>
public class DragonFlightController : MonoBehaviour
{
    [Header("Setup")]
    [Tooltip("Optional: used only if you later want camera-relative movement. Not required for this controller.")]
    [SerializeField] private Transform cameraTransform;
    [SerializeField] private Rigidbody rb;
    [SerializeField] private bool useRigidbodyMovement = true;

    [Header("Input (Legacy Input Manager axes)")]
    [SerializeField] private string horizontalAxis = "Horizontal"; // A/D (yaw assist)
    [SerializeField] private string verticalAxis = "Vertical";     // W/S (throttle)
    [SerializeField] private string hoverAxis = "Hover";           // E/Q (up/down while hovering)
    [SerializeField] private KeyCode toggleHoverKey = KeyCode.Space;
    [SerializeField] private KeyCode speedModifierKey = KeyCode.LeftShift;

    [Header("Modes")]
    [SerializeField] private KeyCode diveKey = KeyCode.V;

    [Header("Look / Turn (Mouse + A/D yaw)")]
    [SerializeField] private float mouseSensitivityX = 220f; // yaw
    [SerializeField] private float mouseSensitivityY = 160f; // pitch
    [SerializeField] private bool invertY = false;
    [SerializeField] private float pitchClamp = 70f;         // normal flight clamp
    [SerializeField] private float keyYawSpeed = 140f;       // extra yaw from A/D
    [SerializeField] private float rotationSmoothTime = 0.08f;

    [Header("Hover / Flight")]
    [SerializeField] private bool startInHoverMode = true;
    [SerializeField] private float hoverHeight = 2f;          // only used when near ground (optional assist)
    [SerializeField] private float hoverVerticalSpeed = 3f;   // E/Q
    [Tooltip("Hard cap for hover turning (Option B). Degrees per second.")]
    [SerializeField] private float hoverYawRate = 80f;
    [Tooltip("Hard cap for hover pitch turning (Option B). Degrees per second.")]
    [SerializeField] private float hoverPitchRate = 60f;

    [Header("Flight Params")]
    [SerializeField] private int minAirSpeed = 4;
    [SerializeField] private int maxAirSpeed = 25;
    [Tooltip("SmoothDamp time (bigger = slower).")]
    [SerializeField] private float acceleration = 1.25f;
    [Tooltip("SmoothDamp time (bigger = slower).")]
    [SerializeField] private float deceleration = 0.60f;
    [Tooltip("SmoothDamp time for coasting down.")]
    [SerializeField] private float momentum = 1.50f;
    [Tooltip("Shift air-brake SmoothDamp time.")]
    [SerializeField] private float glideSpeedDecay = 0.35f;

    [Header("Glide (Hover OFF)")]
    [Tooltip("Base downward sink speed while gliding.")]
    [SerializeField] private float glideDownSpeed = 2.5f;
    [Tooltip("Auto-forward glide speed gained per second while descending.")]
    [SerializeField] private float glideAutoAccel = 6f;
    [Tooltip("Max speed the auto-glide can reach (can be > maxAirSpeed).")]
    [SerializeField] private float glideMaxSpeed = 32f;

    [Header("Dive (Hold V)")]
    [Tooltip("Target speed during dive (Stuka-style).")]
    [SerializeField] private float diveTargetSpeed = 55f;
    [Tooltip("How fast speed ramps toward diveTargetSpeed.")]
    [SerializeField] private float diveAccel = 18f;
    [Tooltip("Dive pitch clamp (Option B). Degrees (negative = down).")]
    [SerializeField] private float divePitchMin = -85f;
    [SerializeField] private float divePitchMax = -45f;
    [Tooltip("Limit yaw rate while diving (deg/sec).")]
    [SerializeField] private float diveYawRate = 55f;
    [Tooltip("Limit pitch rate while diving (deg/sec).")]
    [SerializeField] private float divePitchRate = 45f;

    [Header("Roll / Bank")]
    [SerializeField] private float rollAngle = 45f;
    [SerializeField] private float rollSmoothTime = 0.15f;

    [Header("Grounding")]
    [SerializeField] private Transform groundCheck;
    [SerializeField] private float groundCheckDistance = 2.5f;
    [SerializeField] private LayerMask groundMask = ~0;
    [Tooltip("Ignore 1-frame grounded flicker by requiring grounded for this many seconds.")]
    [SerializeField] private float groundedConfirmTime = 0.08f;

    [Header("UI/Stats")]
    [SerializeField] private FlightStats flightStats;

    public bool IsHoverMode => isHoverMode;
    public bool IsFlying => isFlying;
    public bool IsGliding => isGliding;
    public bool IsDiving => isDiving;
    public bool IsGrounded => isGrounded;
    public float AirSpeed => airSpeed;
    public float RollAngle => currentRollAngle;
    public float Stamina => stamina;
    public float GroundDistance => groundDistance;
    public Vector3 Velocity => currentVelocity;

    private bool isHoverMode;
    private bool isFlying;
    private bool isGliding;
    private bool isGrounded;
    private bool isSpeedModified;
    private bool isDiving;

    private float airSpeed;
    private float stamina;
    private float groundDistance;

    private float airSpeedVelocity;

    private float yaw;
    private float pitch;
    private float smoothedYaw;
    private float smoothedPitch;
    private float yawVel;
    private float pitchVel;

    private float currentRollAngle;
    private float rollVel;

    private float groundedTimer;

    private Vector3 currentVelocity;
    private Vector3 lastPosition;

    private void Awake()
    {
        if (rb == null) rb = GetComponent<Rigidbody>();

        isHoverMode = startInHoverMode;
        stamina = 100f;

        Vector3 e = transform.eulerAngles;
        yaw = smoothedYaw = e.y;
        pitch = smoothedPitch = NormalizePitch(e.x);

        lastPosition = transform.position;

        if (rb != null) rb.useGravity = false;
    }

    private void Update()
    {
        ReadInput();
        UpdateGrounding();
        UpdateRotation(Time.deltaTime);
        UpdateMovement(Time.deltaTime);
        UpdateUI();
        Debug.Log("IsDiving=" + IsDiving);

        currentVelocity = rb != null ? rb.linearVelocity : (transform.position - lastPosition) / Mathf.Max(Time.deltaTime, 0.0001f);
        lastPosition = transform.position;
    }

    private void ReadInput()
    {
        if (Input.GetKeyDown(toggleHoverKey))
        {
            isHoverMode = !isHoverMode;

            if (isHoverMode && rb != null)
            {
                Vector3 v = rb.linearVelocity;
                v.y = 0f;
                rb.linearVelocity = v;
            }
        }

        isSpeedModified = Input.GetKey(speedModifierKey);
        isDiving = Input.GetKey(diveKey);
    }

    private void UpdateGrounding()
    {
        Vector3 origin = groundCheck != null ? groundCheck.position : transform.position;

        bool hit = Physics.Raycast(origin, Vector3.down, out RaycastHit rh,
            groundCheckDistance, groundMask, QueryTriggerInteraction.Ignore);

        if (hit && rh.transform != null && rh.transform.root == transform.root)
        {
            hit = false;
        }

        if (hit)
        {
            groundedTimer += Time.deltaTime;
            if (groundedTimer >= groundedConfirmTime)
            {
                isGrounded = true;
                groundDistance = rh.distance;
            }
        }
        else
        {
            groundedTimer = 0f;
            isGrounded = false;
            groundDistance = groundCheckDistance;
        }
    }

    private void UpdateRotation(float dt)
    {
        float mx = Input.GetAxisRaw("Mouse X");
        float my = Input.GetAxisRaw("Mouse Y");
        float ySign = invertY ? 1f : -1f;

        float ad = Input.GetAxisRaw(horizontalAxis);

        if (isDiving && !isGrounded)
        {
            float desiredYawDelta = (mx * mouseSensitivityX + ad * keyYawSpeed) * dt;
            float desiredPitchDelta = (my * mouseSensitivityY * ySign) * dt;

            desiredYawDelta = Mathf.Clamp(desiredYawDelta, -diveYawRate * dt, diveYawRate * dt);
            desiredPitchDelta = Mathf.Clamp(desiredPitchDelta, -divePitchRate * dt, divePitchRate * dt);

            yaw += desiredYawDelta;
            pitch += desiredPitchDelta;

            pitch = Mathf.Clamp(pitch, divePitchMin, divePitchMax);

            smoothedYaw = Mathf.SmoothDampAngle(smoothedYaw, yaw, ref yawVel, Mathf.Max(0.01f, rotationSmoothTime * 0.6f));
            smoothedPitch = Mathf.SmoothDamp(smoothedPitch, pitch, ref pitchVel, Mathf.Max(0.01f, rotationSmoothTime * 0.6f));
        }
        else
        {
            yaw += mx * mouseSensitivityX * dt;
            yaw += ad * keyYawSpeed * dt;

            pitch += my * mouseSensitivityY * dt * ySign;
            pitch = Mathf.Clamp(pitch, -pitchClamp, pitchClamp);

            if (isHoverMode && !isGrounded)
            {
                float yawDelta = Mathf.DeltaAngle(smoothedYaw, yaw);
                float pitchDelta = pitch - smoothedPitch;

                yawDelta = Mathf.Clamp(yawDelta, -hoverYawRate * dt, hoverYawRate * dt);
                pitchDelta = Mathf.Clamp(pitchDelta, -hoverPitchRate * dt, hoverPitchRate * dt);

                smoothedYaw = smoothedYaw + yawDelta;
                smoothedPitch = smoothedPitch + pitchDelta;
            }
            else
            {
                smoothedYaw = Mathf.SmoothDampAngle(smoothedYaw, yaw, ref yawVel, rotationSmoothTime);
                smoothedPitch = Mathf.SmoothDamp(smoothedPitch, pitch, ref pitchVel, rotationSmoothTime);
            }
        }

        float turnForBank = Mathf.Clamp(mx + ad, -1f, 1f);
        float bankStrength = isDiving ? 1.1f : (isHoverMode ? 0.35f : 1f);
        float targetRoll = -turnForBank * rollAngle * bankStrength;
        currentRollAngle = Mathf.SmoothDamp(currentRollAngle, targetRoll, ref rollVel, rollSmoothTime);

        Quaternion targetRot = Quaternion.Euler(smoothedPitch, smoothedYaw, currentRollAngle);
        ApplyRotation(targetRot);
    }

    private void UpdateMovement(float dt)
    {
        float forwardInput = Input.GetAxisRaw(verticalAxis);
        float hoverInput = Input.GetAxisRaw(hoverAxis);

        bool wantsForward = forwardInput > 0.05f;
        bool wantsBrake = forwardInput < -0.05f;

        bool airborne = !isGrounded;

        UpdateAirspeed(wantsForward, wantsBrake, dt);

        isFlying = airborne && (wantsForward || airSpeed >= minAirSpeed);
        isGliding = airborne && !wantsForward && airSpeed >= minAirSpeed;

        if (airborne && airSpeed > 0.01f)
        {
            ApplyMovement(transform.forward * airSpeed * dt);
        }

        if (!airborne) return;

        if (isDiving)
        {
            airSpeed = Mathf.MoveTowards(airSpeed, diveTargetSpeed, diveAccel * dt);
            ApplyMovement(Vector3.down * (diveAccel * 0.5f) * dt);
            return;
        }

        if (isHoverMode)
        {
            if (Mathf.Abs(hoverInput) > 0.01f)
            {
                ApplyMovement(Vector3.up * hoverInput * hoverVerticalSpeed * dt);
            }
            else if (rb != null)
            {
                Vector3 v = rb.linearVelocity;
                v.y = 0f;
                rb.linearVelocity = v;
            }

            UpdateHoverHeight(dt);
        }
        else
        {
            airSpeed = Mathf.MoveTowards(airSpeed, Mathf.Min(glideMaxSpeed, diveTargetSpeed), glideAutoAccel * dt);
            ApplyMovement(Vector3.down * glideDownSpeed * dt);
        }
    }

    private void UpdateAirspeed(bool wantsForward, bool wantsBrake, float dt)
    {
        float forwardInput = Input.GetAxisRaw(verticalAxis);

        if (isGrounded)
        {
            airSpeed = 0f;
            airSpeedVelocity = 0f;
            return;
        }

        if (isDiving)
        {
            if (wantsBrake)
                airSpeed = Mathf.SmoothDamp(airSpeed, 0f, ref airSpeedVelocity, Mathf.Max(0.01f, deceleration));

            airSpeed = Mathf.Clamp(airSpeed, 0f, Mathf.Max(maxAirSpeed, glideMaxSpeed, diveTargetSpeed));
            return;
        }

        if (!isHoverMode)
        {
            if (wantsForward)
            {
                float target = glideMaxSpeed;
                airSpeed = Mathf.SmoothDamp(airSpeed, target, ref airSpeedVelocity, Mathf.Max(0.01f, acceleration));
            }
            else if (wantsBrake)
            {
                airSpeed = Mathf.SmoothDamp(airSpeed, 0f, ref airSpeedVelocity, Mathf.Max(0.01f, deceleration));
            }

            if (isSpeedModified)
            {
                airSpeed = Mathf.SmoothDamp(airSpeed, 0f, ref airSpeedVelocity, Mathf.Max(0.01f, glideSpeedDecay));
            }

            airSpeed = Mathf.Clamp(airSpeed, 0f, Mathf.Max(maxAirSpeed, glideMaxSpeed));
            return;
        }

        if (wantsForward)
        {
            float targetSpeed = maxAirSpeed * Mathf.Clamp01(forwardInput);
            airSpeed = Mathf.SmoothDamp(airSpeed, targetSpeed, ref airSpeedVelocity, Mathf.Max(0.01f, acceleration));
        }
        else if (wantsBrake)
        {
            airSpeed = Mathf.SmoothDamp(airSpeed, 0f, ref airSpeedVelocity, Mathf.Max(0.01f, deceleration));
        }
        else
        {
            airSpeed = Mathf.SmoothDamp(airSpeed, 0f, ref airSpeedVelocity, Mathf.Max(0.01f, momentum));
        }

        if (isSpeedModified)
        {
            airSpeed = Mathf.SmoothDamp(airSpeed, 0f, ref airSpeedVelocity, Mathf.Max(0.01f, glideSpeedDecay));
        }

        airSpeed = Mathf.Clamp(airSpeed, 0f, maxAirSpeed);
    }

    private void UpdateHoverHeight(float dt)
    {
        if (!isHoverMode || !isGrounded) return;

        float heightDelta = hoverHeight - groundDistance;
        if (Mathf.Abs(heightDelta) > 0.02f)
        {
            ApplyMovement(Vector3.up * heightDelta * dt);
        }
    }

    private void ApplyMovement(Vector3 displacement)
    {
        if (useRigidbodyMovement && rb != null)
            rb.MovePosition(rb.position + displacement);
        else
            transform.position += displacement;
    }

    private void ApplyRotation(Quaternion targetRotation)
    {
        if (useRigidbodyMovement && rb != null)
            rb.MoveRotation(targetRotation);
        else
            transform.rotation = targetRotation;
    }

    private void UpdateUI()
    {
        if (flightStats == null) return;

        flightStats.CurrentSpeed(airSpeed);
        flightStats.CurrentStamina(stamina);
        flightStats.SetMaxAirSpeed(maxAirSpeed);
        flightStats.SetMinAirSpeed(minAirSpeed);
        flightStats.SetMaxStamina(100);
        flightStats.SetMinStamina(0);
    }

    private static float NormalizePitch(float xDegrees)
    {
        while (xDegrees > 180f) xDegrees -= 360f;
        while (xDegrees < -180f) xDegrees += 360f;
        return xDegrees;
    }
}
