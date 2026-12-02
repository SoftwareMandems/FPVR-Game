using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.SceneManagement;

namespace FPVR.PhysicsLab
{
    public sealed class PhysicsLabSession : MonoBehaviour
    {
        public const string ScenePath = "Assets/FPVR/PhysicsLab/Scenes/PhysicsLab.unity";

        [SerializeField] DroneFlight dronePrefab;
        [SerializeField] Vector3 restSpawn = new Vector3(0, .12f, 0);
        [SerializeField, Range(.001f, .05f)] float fixedStepSeconds = 1f / 90f;
        [SerializeField] PhysicsReferenceDrone referenceDrone;

        public DroneFlight Drone { get; private set; }
        public PhysicsExperimentRunner Runner { get; private set; }
        public PhysicsReferenceDrone ReferenceDrone => referenceDrone;

        PhysicsLabRoom room;
        InputAction observationPosition, observationRotation;
        TrackedPoseDriver observationTracking;
        float previousFixedStep;
        bool setFixedStep;

        void Awake()
        {
            if (!dronePrefab)
            {
                Debug.LogError("PhysicsLab requires the shared FPVR drone prefab.", this);
                enabled = false;
                return;
            }

            previousFixedStep = Time.fixedDeltaTime;
            Time.fixedDeltaTime = fixedStepSeconds;
            setFixedStep = true;
            room = new PhysicsLabRoom(transform);
            AttachObservationTracking(room.Observation);
            Drone = Instantiate(dronePrefab, restSpawn, Quaternion.identity, transform);
            Drone.name = "FPVR experiment drone";
            Camera fpv = CreatePilot();

            Runner = gameObject.AddComponent<PhysicsExperimentRunner>();
            Runner.Initialize(Drone, room.Ground, room.Wall, restSpawn);
            var telemetry = gameObject.AddComponent<PhysicsTelemetryOverlay>();
            telemetry.Attach(Drone, room.Observation);
            gameObject.AddComponent<PhysicsLabPanel>().Attach(Runner, fpv, room.Observation, telemetry);
        }

        Camera CreatePilot()
        {
            var pilot = new GameObject("FPV pilot rig").AddComponent<DroneView>();
            pilot.transform.SetParent(transform, false);
            var offset = new GameObject("Tracking offset").transform;
            offset.SetParent(pilot.transform, false);
            Camera camera = PhysicsLabRoom.CreateCamera(offset, "FPV camera", .04f, 72);
            camera.GetComponent<AudioListener>().enabled = false;
            camera.enabled = false;
            pilot.drone = Drone;
            pilot.trackingOffset = offset;
            pilot.view = camera;
            return camera;
        }

        void AttachObservationTracking(Camera camera)
        {
            observationPosition = new InputAction("Observation head position", InputActionType.Value, "<XRHMD>/centerEyePosition");
            observationRotation = new InputAction("Observation head rotation", InputActionType.Value, "<XRHMD>/centerEyeRotation");
            observationTracking = camera.gameObject.AddComponent<TrackedPoseDriver>();
            observationTracking.positionInput = new InputActionProperty(observationPosition);
            observationTracking.rotationInput = new InputActionProperty(observationRotation);
            observationTracking.ignoreTrackingState = true;
        }

        void OnDestroy()
        {
            if (observationTracking) observationTracking.enabled = false;
            observationPosition?.Dispose();
            observationRotation?.Dispose();
            room?.Dispose();
            if (setFixedStep) Time.fixedDeltaTime = previousFixedStep;
        }
    }

    static class PhysicsTelemetryBootstrap
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Subscribe()
        {
            SceneManager.sceneLoaded -= AttachToFlightCameras;
            SceneManager.sceneLoaded += AttachToFlightCameras;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AttachInitialScene() => AttachToFlightCameras(SceneManager.GetActiveScene(), LoadSceneMode.Single);

        static void AttachToFlightCameras(Scene scene, LoadSceneMode loadMode)
        {
            foreach (var pilot in Object.FindObjectsByType<DroneView>())
            {
                if (pilot.gameObject.scene != scene || !pilot.drone || !pilot.view ||
                    pilot.GetComponentInParent<PhysicsLabSession>() || pilot.GetComponent<PhysicsTelemetryOverlay>()) continue;
                pilot.gameObject.AddComponent<PhysicsTelemetryOverlay>().Attach(pilot.drone, pilot.view);
            }
        }
    }
}
