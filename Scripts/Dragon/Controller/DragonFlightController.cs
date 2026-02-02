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
    [SerializeField] private string hoverAxis = "Hover";           // e.g., E/Q or triggers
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
    [SerializeField] private string isDivingParam = "IsDiving";
    [SerializeField] private float hoverHeight = 2f;
    [SerializeField] private float hoverVerticalSpeed = 3f;
    [SerializeField] private float gravity = -9.81f;

    [Header("Flight Params")]
    [SerializeField] private int minAirSpeed = 4;
    [SerializeField] private int maxAirSpeed = 25;
    [SerializeField] private float acceleration = 0.25f;      // time to speed up
    [SerializeField] private float deceleration = 0.30f;      // time to slow down
    [SerializeField] private float momentum = 0.4f;           // glide slow-down smoothing
    [SerializeField] private float glideDecay = 0.35f;
    [SerializeField] private float glideSpeedDecay = 0.25f;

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
private float GlideMomentum01 =>
    Mathf.Clamp01(momentum / Mathf.Max(0.01f, maxAirSpeed));



    private bool isHoverMode;
    private bool isFlying;
    private bool isGliding;
    private bool isGrounded;
    private bool isSpeedModified;
    private bool isDiving;
    private bool prevHoverMode;


    private float airSpeed;
    private float stamina;
    private float groundDistance;

    private float verticalVelocity;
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

    private Transform Cam => cameraTransform != null
        ? cameraTransform
        : (Camera.main != null ? Camera.main.transform : null);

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
    }

    private void Update()
    {
        ReadInput();
        UpdateGrounding();
        UpdateRotation(Time.deltaTime);
        UpdateMovement(Time.deltaTime);
        UpdateFlightStats(Time.deltaTime);
        UpdateUI();

        currentVelocity = rb != null ? rb.linearVelocity : (transform.position - lastPosition) / Mathf.Max(Time.deltaTime, 0.0001f);
        lastPosition = transform.position;
    }

    private void ReadInput()
    {
        prevHoverMode = isHoverMode;

        if (Input.GetKeyDown(toggleHoverKey))
            isHoverMode = !isHoverMode;

        isSpeedModified = Input.GetKey(speedModifierKey);
        isDiving = Input.GetKey(diveKey);

        // If we just turned hover ON, kill any downward motion immediately (perfect hover).
        if (!prevHoverMode && isHoverMode)
        {
            verticalVelocity = 0f; // if you still use it anywhere

            if (rb != null)
            {
                var v = rb.linearVelocity;
                v.y = 0f;
                rb.linearVelocity = v;
            }
        }
    }


    private void UpdateGrounding()
    {
        Vector3 origin = groundCheck != null ? groundCheck.position : transform.position;
        Debug.DrawRay(origin, Vector3.down * groundCheckDistance, isGrounded ? Color.green : Color.red);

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
        // Mouse look (yaw + pitch)
        float mx = Input.GetAxisRaw("Mouse X");
        float my = Input.GetAxisRaw("Mouse Y");

        float ySign = invertY ? 1f : -1f;

        yaw += mx * mouseSensitivityX * dt;

        // A/D also turns (yaw) even if mouse isn't moved
        float ad = Input.GetAxisRaw(horizontalAxis);
        yaw += ad * keyYawSpeed * dt;

        pitch += my * mouseSensitivityY * dt * ySign;
        pitch = Mathf.Clamp(pitch, -pitchClamp, pitchClamp);

        // Smooth rotation (prevents jitter)
        smoothedYaw = Mathf.SmoothDampAngle(smoothedYaw, yaw, ref yawVel, rotationSmoothTime);
        smoothedPitch = Mathf.SmoothDamp(smoothedPitch, pitch, ref pitchVel, rotationSmoothTime);

        // Bank based on turn input (mouse X + A/D)
        float turn = Mathf.Clamp(mx + ad, -1f, 1f);
        float targetRoll = -turn * rollAngle; // negative so right-turn banks right visually
        currentRollAngle = Mathf.SmoothDamp(currentRollAngle, targetRoll, ref rollVel, rollSmoothTime);

        Quaternion targetRot = Quaternion.Euler(smoothedPitch, smoothedYaw, currentRollAngle);
        ApplyRotation(targetRot);
    }

    private void UpdateMovement(float dt)
    {
        // Forward/back input affects throttle intention
        float forwardInput = Input.GetAxisRaw(verticalAxis); // W/S
        float hoverInput = Input.GetAxisRaw(hoverAxis);

        bool wantsForward = forwardInput > 0.05f;
        bool wantsBrake = forwardInput < -0.05f;

        UpdateAirspeed(wantsForward, wantsBrake, dt);
        UpdateHoverHeight(dt);

        // Consider "flying" when in hover mode and speed is above threshold or pushing forward
        isFlying = isHoverMode && (wantsForward || airSpeed >= minAirSpeed);
        isGliding = isHoverMode && !wantsForward && airSpeed >= minAirSpeed;

        if (rb != null)
            rb.useGravity = !isHoverMode;

        // Forward motion in the dragon's facing direction (mouse controls facing)
        if (isFlying || isGliding)
        {
            Vector3 forwardMove = transform.forward * airSpeed * dt;
            ApplyMovement(forwardMove);
        }

        if (isHoverMode)
        {
            // Manual vertical control
            if (Mathf.Abs(hoverInput) > 0.01f)
            {
                Vector3 verticalMove = Vector3.up * hoverInput * hoverVerticalSpeed * dt;
                ApplyMovement(verticalMove);
            }
            else if (isGliding && airSpeed > 0f)
            {
                // gentle sink while gliding
                float glideFall = Mathf.Lerp(0f, gravity, glideDecay / Mathf.Max(airSpeed, 0.01f));

                // more momentum => less sink (tune 0.35f)
                float sinkMult = Mathf.Lerp(1f, 0.35f, GlideMomentum01);

                ApplyMovement(Vector3.up * (glideFall * sinkMult) * dt);


            }
        }
        else
        {
            ApplyGravity(dt);
        }
    }

    private void UpdateAirspeed(bool wantsForward, bool wantsBrake, float dt)
    {
        // Throttle model:
        // - W increases toward max
        // - S decreases faster toward 0
        // - No input eases toward 0 using momentum (glide)
        float forwardInput = Input.GetAxisRaw(verticalAxis); // W/S

        if (isHoverMode)
        {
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
                airSpeed = Mathf.SmoothDamp(airSpeed, 0f, ref airSpeedVelocity, Mathf.Max(0.01f, deceleration));
            }
            else
            {
                float slowMult = isGliding ? Mathf.Lerp(1f, 0.25f, GlideMomentum01) : 1f;
                airSpeed = Mathf.SmoothDamp(airSpeed, 0f, ref airSpeedVelocity, Mathf.Max(0.01f, momentum) * slowMult);

            }

            // Shift = dump speed quicker while gliding (like �air brake�)
            if (isSpeedModified)
                airSpeed = Mathf.SmoothDamp(airSpeed, 0f, ref airSpeedVelocity, Mathf.Max(0.01f, glideSpeedDecay));
        }
        else
        {
            // Not in hover mode: on ground or falling
            if (isGrounded)
                airSpeed = 0f;
            else
                airSpeed = Mathf.SmoothDamp(airSpeed, 0f, ref airSpeedVelocity, Mathf.Max(0.01f, acceleration));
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

    private void ApplyGravity(float dt)
    {
        verticalVelocity += gravity * dt;
        Vector3 fall = Vector3.up * verticalVelocity * dt;
        ApplyMovement(fall);

        if (isGrounded)
            verticalVelocity = 0f;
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
        // Keep your original stamina idea: drain while flying/gliding in hover mode
        if (isHoverMode && (isFlying || isGliding))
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
        // Unity euler pitch can come in as 350 instead of -10, normalize to [-180, 180]
        while (xDegrees > 180f) xDegrees -= 360f;
        while (xDegrees < -180f) xDegrees += 360f;
        return xDegrees;
    }
}
