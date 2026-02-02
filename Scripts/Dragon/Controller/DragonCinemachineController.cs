using Unity.Cinemachine;
using UnityEngine;

[DisallowMultipleComponent]
public class DragonCinemachineController : MonoBehaviour
{
    [Header("Setup")]
    [SerializeField] private CinemachineCamera virtualCamera;
    [SerializeField] private Transform followTarget;
    [SerializeField] private Transform lookAtTarget;
    [SerializeField] private DragonFlightController flightController;

    [Header("Roll")]
    [SerializeField] private bool applyRollToDutch = true;
    [SerializeField] private float dutchSmoothTime = 0.15f;
    [SerializeField] private float maxDutchAngle = 15f;

    private float dutchVelocity;

    private void Awake()
    {
        if (virtualCamera == null)
        {
            virtualCamera = GetComponent<CinemachineCamera>();
        }

        if (flightController == null)
        {
            flightController = GetComponentInParent<DragonFlightController>();
        }

        if (flightController != null)
        {
            if (followTarget == null)
            {
                followTarget = flightController.transform;
            }

            if (lookAtTarget == null)
            {
                lookAtTarget = flightController.transform;
            }
        }
    }

    private void OnEnable()
    {
        ApplyTargets();
    }

    private void Update()
    {
        ApplyTargets();
        ApplyDutch();
    }

    private void ApplyTargets()
    {
        if (virtualCamera == null)
        {
            return;
        }

        if (followTarget != null && virtualCamera.Follow != followTarget)
        {
            virtualCamera.Follow = followTarget;
        }

        if (lookAtTarget != null && virtualCamera.LookAt != lookAtTarget)
        {
            virtualCamera.LookAt = lookAtTarget;
        }
    }

    private void ApplyDutch()
    {
        if (!applyRollToDutch || virtualCamera == null || flightController == null)
        {
            return;
        }

        float targetDutch = Mathf.Clamp(-flightController.RollAngle, -maxDutchAngle, maxDutchAngle);
        float currentDutch = virtualCamera.Lens.Dutch;
        float smoothedDutch = Mathf.SmoothDamp(currentDutch, targetDutch, ref dutchVelocity, dutchSmoothTime);
        virtualCamera.Lens.Dutch = smoothedDutch;
    }
}
