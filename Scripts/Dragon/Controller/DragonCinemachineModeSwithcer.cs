using UnityEngine;
using Unity.Cinemachine;

public class DragonCinemachineModeSwitcher : MonoBehaviour
{
    [SerializeField] private DragonFlightController flight;
    [SerializeField] private CinemachineCamera flightCam;
    [SerializeField] private CinemachineCamera diveCam;

    [SerializeField] private int flightPriority = 10;
    [SerializeField] private int divePriority = 20;

    private void Awake()
    {
        if (!flight) flight = GetComponent<DragonFlightController>();
    }

    private void LateUpdate()
    {
        bool diving = flight != null && flight.IsDiving && !flight.IsGrounded;

        flightCam.Priority = diving ? 10 : 20;
        diveCam.Priority = diving ? 20 : 10;
    }

}
