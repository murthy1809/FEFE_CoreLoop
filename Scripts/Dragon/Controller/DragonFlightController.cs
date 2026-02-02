using UnityEngine;

public class DragonFlightController : MonoBehaviour
{
    [Header("Setup")]
    [Tooltip("Optional: if null, will use Camera.main for input reference (not required for flight).")]
    [SerializeField] private Transform cameraTransform;
    [SerializeField] private Rigidbody rb;
    [SerializeField] private bool useRigidbodyMovement = true;

    [Header("Input (Legacy Input Manager axes)")]
    [SerializeField] private string horizontalAxis = "Horizontal"; // A/D
    [SerializeField] private string verticalAxis = "Vertical";     // W/S
    [SerializeField] private string hoverAxis = "Hover";           // e.g., E/Q
    [SerializeField] private KeyCode toggleHoverKey = KeyCode.Space;
    [SerializeField] private KeyCode speedModifierKey = KeyCode.LeftShift;

    [Header("Glide / Dive")]
    [SerializeField] private KeyCode diveKey = KeyCode.V;
    [SerializeField] private float glideDownSpeed = 2.5f;   // hover OFF descent speed
    [SerializeField] private float diveDownSpeed = 10f;     // hold V descent speed

    [Header("Look / Turn (Mouse + A/D yaw)")]
    [SerializeField] private float mouseSensitivityX = 220f; // yaw
    [SerializeField] private float mouseSensitivityY = 160f; // pitch
    [SerializeField] private bool invertY = false;
    [SerializeField] private float pitchClamp = 70f;
    [SerializeField] private float keyYawSpeed = 140f;       // extra yaw from A/D
    [SerializeField] private float rotationSmoothTime = 0.08f;

    [Header("Hover / Flight")]
    [SerializeField] private bool startInHoverMode = true;
    [SerializeField] private float hoverHeight = 2f;
    [SerializeField] private float hoverVerticalSpeed = 3f;

    [Header("Flight Params")]
    [SerializeField] private int minAirSpeed = 4;
    [SerializeField] private int maxAirSpeed = 25;
    [SerializeField] private float acceleration = 1.25f;     // SmoothDamp time (bigger = slower)
    [SerializeField] private float deceleration = 0.60f;     // SmoothDamp time
    [SerializeField] private float momentum = 1.50f;         // SmoothDamp time (coast)
    [SerializeField] private float glideSpeedDecay = 0.35f;  // Shift "air brake" SmoothDamp time

    [Header("Stamina")]
    [SerializeField] private int maxStamina = 100;
    [SerializeField] private int minStamina = 0;
    [SerializeField] private float staminaDrainRate = 0.02f;
    [SerializeField] private float staminaRegenRate = 0.02f;

    [Header("Roll / Bank")]
    [SerializeField] private float rollAngle = 45f;
    [SerializeField] private float rollSmoothTime = 0.15f;

    [Header("Grounding")]
    [SerializeField] private Transform groundCheck;
    [SerializeField] private float groundCheckDistance = 2.5f;
    [SerializeField] private LayerMask groundMask = ~0;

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

    // Reuse existing "momentum" (time constant) as a normalized factor for glide tuning
    private float GlideMomentum01 => Mathf.Clamp01(momentum / Mathf.Max(0.01f, maxAirSpeed));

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

    // Rotation state
    private float yaw;
    private float pitch;
    private float smoothedYaw;
    private float smoothedPitch;
    private float yawVel;
    private float pitchVel;

    // Bank state
    private float currentRollAngle;
    private float rollVel;

    private Vector3 currentVelocity;
    private Vector3 lastPosition;

    private void Awake()
    {
        if (rb == null) rb = GetComponent<Rigidbody>();

        isHoverMode = startInHoverMode;
        stamina = maxStamina;

        // Initialize rotation from current transform
        Vector3 e = transform.eulerAngles;
        yaw = smoothedYaw = e.y;
        pitch = smoothedPitch = NormalizePitch(e.x);

        lastPosition = transform.position;

        // We control vertical motion ourselves (hover/glide/dive), so don't let Unity gravity fight us.
        if (rb != null) rb.useGravity = false;
    }

    private void Update()
    {
        ReadInput();
       // UpdateGrounding();
        UpdateRotation(Time.deltaTime);
        UpdateMovement(Time.deltaTime);
        UpdateFlightStats(Time.deltaTime);
        UpdateUI();

        currentVelocity = rb != null ? rb.linearVelocity : (transform.position - lastPosition) / Mathf.Max(Time.deltaTime, 0.0001f);
        lastPosition = transform.position;
    }

    private void ReadInput()
    {
        if (Input.GetKeyDown(toggleHoverKey))
        {
            isHoverMode = !isHoverMode;

            // Perfect hover: when turning hover ON, kill vertical velocity immediately.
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

        if (Physics.Raycast(origin, Vector3.down, out RaycastHit hit,
               groundCheckDistance, groundMask, QueryTriggerInteraction.Ignore))
        {
            isGrounded = true;
            groundDistance = hit.distance;
        }
        else
        {
            isGrounded = false;
            groundDistance = groundCheckDistance;
        }


    }

    private void UpdateRotation(float dt)
    {
        float mx = Input.GetAxisRaw("Mouse X");
        float my = Input.GetAxisRaw("Mouse Y");
        float ySign = invertY ? 1f : -1f;

        yaw += mx * mouseSensitivityX * dt;

        // A/D also turns (yaw)
        float ad = Input.GetAxisRaw(horizontalAxis);
        yaw += ad * keyYawSpeed * dt;

        pitch += my * mouseSensitivityY * dt * ySign;
        pitch = Mathf.Clamp(pitch, -pitchClamp, pitchClamp);

        smoothedYaw = Mathf.SmoothDampAngle(smoothedYaw, yaw, ref yawVel, rotationSmoothTime);
        smoothedPitch = Mathf.SmoothDamp(smoothedPitch, pitch, ref pitchVel, rotationSmoothTime);

        // Bank based on turning
        float turn = Mathf.Clamp(mx + ad, -1f, 1f);
        float targetRoll = -turn * rollAngle;
        currentRollAngle = Mathf.SmoothDamp(currentRollAngle, targetRoll, ref rollVel, rollSmoothTime);

        Quaternion targetRot = Quaternion.Euler(smoothedPitch, smoothedYaw, currentRollAngle);
        ApplyRotation(targetRot);
    }

    private void UpdateMovement(float dt)
    {
        float forwardInput = Input.GetAxisRaw(verticalAxis); // W/S
        float hoverInput = Input.GetAxisRaw(hoverAxis);

        bool wantsForward = forwardInput > 0.05f;
        bool wantsBrake = forwardInput < -0.05f;

        bool airborne = !isGrounded;

        UpdateAirspeed(wantsForward, wantsBrake, dt);

        // Flying/gliding should work even when hover is OFF (you still want forward flight while descending).
        isFlying = airborne && (wantsForward || airSpeed >= minAirSpeed);
        isGliding = airborne && !wantsForward && airSpeed >= minAirSpeed;

        // Forward motion (works in both hover ON and hover OFF as long as you're airborne)
        if (airborne && airSpeed > 0.01f)
        {
            Vector3 forwardMove = transform.forward * airSpeed * dt;
            ApplyMovement(forwardMove);
        }

        // Vertical behavior priority: Dive > Hover Hold (perfect) > Glide Down
        if (!airborne)
        {
            // Grounded behavior
            return;
        }

        if (isDiving)
        {
            ApplyMovement(Vector3.down * diveDownSpeed * dt);
            return;
        }

        if (isHoverMode)
        {
            // Hover ON: manual up/down if axis used, otherwise perfect hover (no vertical movement).
            if (Mathf.Abs(hoverInput) > 0.01f)
            {
                ApplyMovement(Vector3.up * hoverInput * hoverVerticalSpeed * dt);
            }
            else
            {
                if (rb != null)
                {
                    Vector3 v = rb.linearVelocity;
                    v.y = 0f;
                    rb.linearVelocity = v;
                }
            }

            // Optional: when hovering near ground, maintain a stable hover height.
            UpdateHoverHeight(dt);
        }
        else
        {
            // Hover OFF: controlled descent (glide down), but reduce sink a bit at higher speed.
            float sinkMult = isGliding ? Mathf.Lerp(1f, 0.5f, GlideMomentum01) : 1f;
            ApplyMovement(Vector3.down * (glideDownSpeed * sinkMult) * dt);
        }
    }

    private void UpdateAirspeed(bool wantsForward, bool wantsBrake, float dt)
    {
        float forwardInput = Input.GetAxisRaw(verticalAxis); // W/S

        if (isGrounded)
        {
            airSpeed = 0f;
            airSpeedVelocity = 0f;
            return;
        }

        if (wantsForward)
        {
            float targetSpeed = maxAirSpeed * Mathf.Clamp01(forwardInput);

            airSpeed = Mathf.SmoothDamp(
                airSpeed,
                targetSpeed,
                ref airSpeedVelocity,
                Mathf.Max(0.01f, acceleration)
            );
        }
        else if (wantsBrake)
        {
            airSpeed = Mathf.SmoothDamp(
                airSpeed,
                0f,
                ref airSpeedVelocity,
                Mathf.Max(0.01f, deceleration)
            );
        }
        else
        {
            // coast down
            airSpeed = Mathf.SmoothDamp(
                airSpeed,
                0f,
                ref airSpeedVelocity,
                Mathf.Max(0.01f, momentum)
            );
        }

        // Shift "air brake"
        if (isSpeedModified)
        {
            airSpeed = Mathf.SmoothDamp(
                airSpeed,
                0f,
                ref airSpeedVelocity,
                Mathf.Max(0.01f, glideSpeedDecay)
            );
        }

        airSpeed = Mathf.Clamp(airSpeed, 0f, maxAirSpeed);
    }

    private void UpdateHoverHeight(float dt)
    {
        if (!isHoverMode || !isGrounded) return;

        float heightDelta = hoverHeight - groundDistance;
        if (Mathf.Abs(heightDelta) > 0.02f)
        {
            Vector3 adjustment = Vector3.up * heightDelta * dt;
            ApplyMovement(adjustment);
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

    private void UpdateFlightStats(float dt)
    {
        // Drain while airborne and moving (flying/gliding)
        if (!isGrounded && (isFlying || isGliding))
            stamina = Mathf.Max(minStamina, stamina - staminaDrainRate);
        else
            stamina = Mathf.Min(maxStamina, stamina + staminaRegenRate);
    }

    private void UpdateUI()
    {
        if (flightStats == null) return;

        flightStats.CurrentSpeed(airSpeed);
        flightStats.CurrentStamina(stamina);
        flightStats.SetMaxAirSpeed(maxAirSpeed);
        flightStats.SetMinAirSpeed(minAirSpeed);
        flightStats.SetMaxStamina(maxStamina);
        flightStats.SetMinStamina(minStamina);
    }

    private static float NormalizePitch(float xDegrees)
    {
        while (xDegrees > 180f) xDegrees -= 360f;
        while (xDegrees < -180f) xDegrees += 360f;
        return xDegrees;
    }
}
