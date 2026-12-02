using System;
using System.Collections.Generic;
using FPVR.Tutorials;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR;

namespace FPVR
{
    [DefaultExecutionOrder(-100)]
    public class TrainingDemo : MonoBehaviour
    {
        [Header("Saved scene references")]
        public DroneFlight drone;
        public DroneView pilot;
        [Tooltip("Direct child gates are flown in Hierarchy order, top to bottom.")]
        public Transform gateContainer;
        public Transform[] rotors;
        [SerializeField] string mainMenuScene;
        [Header("Drone model")]
        [Tooltip("Imported drone model or prefab to show instead of the built-in box drone. Leave empty to keep the boxes.")]
        public GameObject droneModel;
        [Tooltip("Size of the model relative to the drone's collider footprint.")]
        public float droneModelSize = 1f;
        [Tooltip("Child objects whose names start with this are spun as propellers.")]
        public string propellerPrefix = "helix";
        [Header("Course appearance")]
        public Color activeGateColor = new Color(1, .45f, .1f);
        public Color passedGateColor = new Color(.25f, .95f, .5f);
        public float droneClearanceRadius = .29f;

        const string ChooseAnotherLevel = "Choose another level";
        const string ReturnToMainMenu = "Return to main menu";
        const string ReleaseControls = "Release the sticks and flight keys to continue.";
        const string RestoreControllers = "Restore headset tracking and controllers to continue.";
        const string Controls = "Space / Shift: throttle   W / S: pitch   Q / E: roll   A / D: yaw\n" +
            "Gamepad and Quest use Mode 2: left stick controls throttle and yaw, right stick controls pitch and roll.\n" +
            "R / gamepad Y / Quest X: restart   C: switch desktop camera";
        static readonly string[] BriefingOptions = { "Start flight", ChooseAnotherLevel, ReturnToMainMenu };
        static readonly string[] PauseOptions = { "Resume", "Restart level", ChooseAnotherLevel, ReturnToMainMenu };
        static readonly string[] CrashOptions = { "Restart level", ChooseAnotherLevel, ReturnToMainMenu };
        static readonly string[] CompleteOptions = { "Retry level", ChooseAnotherLevel, ReturnToMainMenu };
        static readonly string[] StartingOptions = { "Cancel" };

        TrainingGate[] gates;
        DroneAudio sounds;
        TutorialHud hud;
        TutorialInput input;
        TutorialPhase phase;
        string launchMenuScene, notice;
        int selected, nextGate;
        float elapsed, neutralTime;
        bool waitingForNeutral, resumeArmed, hadXR, leaving;
        Vector3 previous, resumeVelocity, resumeAngularVelocity;
        Vector3[] rotorHubs; float[] rotorSpin;

        void Start()
        {
            if (!drone || !pilot || !pilot.view || !gateContainer)
            { Debug.LogError("Training Manager: assign Drone, Pilot with a camera, and Gate Container.", this); enabled = false; return; }
            SceneVisuals.Apply(pilot.view);
            var list = new List<TrainingGate>();
            foreach (Transform child in gateContainer)
            {
                var gate = child.GetComponent<TrainingGate>();
                if (gate && gate.isActiveAndEnabled) list.Add(gate);
            }
            gates = list.ToArray();
            sounds = drone.GetComponent<DroneAudio>();
            if (!sounds) sounds = drone.gameObject.AddComponent<DroneAudio>();
            SetUpRotors();
            // Ensure editable TextMesh labels use a supported built-in font and its material.
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            foreach (var label in FindObjectsByType<TextMesh>())
            {
                if (label.gameObject.scene != gameObject.scene) continue;
                label.font = font;
                label.GetComponent<Renderer>().sharedMaterial = font.material;
            }
            Time.fixedDeltaTime = 1f / 90f;
            Application.targetFrameRate = 90;
            LevelSelectionNavigation.TryTakeCourse(gameObject.scene.path, out _, out launchMenuScene);
            input = new TutorialInput();
            hud = gameObject.AddComponent<TutorialHud>();
            hud.IsVR = XRSettings.isDeviceActive;
            hud.Attach(pilot.view);
            hud.Choose = Choose;
            drone.ResetCourse += ResetRun;
            ResetRun();
        }

        void SetUpRotors()
        {
            if (rotors == null) rotors = new Transform[0];
            rotorSpin = new float[rotors.Length];
            for (int i = 0; i < rotors.Length; i++) rotorSpin[i] = i % 2 == 0 ? 1 : -1;
            if (droneModel)
            {
                var swapped = DroneModel.Apply(drone, droneModel, droneModelSize, propellerPrefix);
                if (swapped.rotors.Length > 0) { rotors = swapped.rotors; rotorSpin = swapped.spin; }
                else Debug.LogWarning("Drone model has no children starting with '" + propellerPrefix + "', so no propellers will spin.", this);
            }
            // Spin each propeller about its own hub along the drone's up axis, whatever its mesh pivot is.
            rotorHubs = new Vector3[rotors.Length];
            for (int i = 0; i < rotors.Length; i++)
                if (rotors[i]) rotorHubs[i] = drone.transform.InverseTransformPoint(DroneModel.Centre(rotors[i]));
        }

        void ResetRun()
        {
            nextGate = 0;
            elapsed = 0;
            resumeArmed = false;
            Highlight();
            if (pilot.IsVR) pilot.Recenter();
            ShowMenu(TutorialPhase.Guide);
        }

        void Highlight()
        {
            for (int i = 0; i < gates.Length; i++)
                gates[i].Highlight(i < nextGate ? 2 : (i == nextGate ? 1 : 0), activeGateColor, passedGateColor);
        }

        void Update()
        {
            if (input == null || leaving) return;

            hud.IsVR = XRSettings.isDeviceActive;
            hadXR |= hud.IsVR;
            input.Poll();
            if (FlightSettingsMenu.IsBlockingInput)
            {
                if (phase == TutorialPhase.Flying)
                {
                    if (drone.crashed) ShowMenu(TutorialPhase.Crashed);
                    else PauseFlight();
                }
                neutralTime = 0;
                return;
            }
            if (input.Restart)
            {
                drone.ResetDrone();
                return;
            }

            if (waitingForNeutral)
            {
                if (input.Pause || input.Confirm) ShowMenu(phase);
                else WarmFlight();
                return;
            }

            if (phase == TutorialPhase.Flying)
            {
                if (drone.crashed) ShowMenu(TutorialPhase.Crashed);
                else if (!CanFly()) PauseFlight("Restore focus or headset tracking, then choose Resume.");
                else if (input.Pause) PauseFlight();
                return;
            }

            if (input.Pause)
            {
                if (phase == TutorialPhase.Paused) PrepareFlight();
                else Exit(showLevelSelection: true);
                return;
            }

            int count = hud.Options.Length;
            hud.Selected = selected = (selected + input.Move + count) % count;
            if (input.Confirm) Choose(selected);
        }

        void LateUpdate()
        {
            if (phase != TutorialPhase.Flying) return;
            if (drone.armed) elapsed += Time.deltaTime;
            Vector3 now = drone.transform.position;
            if (drone.armed && nextGate < gates.Length && gates[nextGate].Crossed(previous, now, droneClearanceRadius))
            {
                nextGate++;
                Highlight();
                if (nextGate == gates.Length)
                {
                    sounds.PlayJackpot();
                    ShowMenu(TutorialPhase.Complete);
                    return;
                }
                sounds.PlayCoin(nextGate);
            }
            previous = now;
            if (drone.armed && rotors != null)
                for (int i = 0; i < rotors.Length; i++)
                    if (rotors[i])
                        rotors[i].RotateAround(drone.transform.TransformPoint(rotorHubs[i]), drone.transform.up, rotorSpin[i] * 1800 * Time.deltaTime);
            Present();
        }

        void Suspend()
        {
            drone.enabled = false;
            drone.armed = false;
            if (!drone.Body.isKinematic)
            {
                drone.Body.linearVelocity = Vector3.zero;
                drone.Body.angularVelocity = Vector3.zero;
                drone.Body.isKinematic = true;
            }
        }

        void ShowMenu(TutorialPhase menuPhase, string message = "")
        {
            phase = menuPhase;
            waitingForNeutral = false;
            selected = 0;
            notice = message;
            Suspend();
            Present();
        }

        void PauseFlight(string message = "")
        {
            if (phase != TutorialPhase.Flying) return;
            resumeArmed = drone.armed;
            resumeVelocity = drone.Body.linearVelocity;
            resumeAngularVelocity = drone.Body.angularVelocity;
            ShowMenu(TutorialPhase.Paused, message);
        }

        void PrepareFlight()
        {
            waitingForNeutral = true;
            neutralTime = 0;
            selected = 0;
            notice = ReleaseControls;
            Present();
        }

        bool CanFly() => (Application.isFocused || Application.isBatchMode) &&
            ((!hadXR && Application.platform != RuntimePlatform.Android) || TutorialInput.XRReady());

        void WarmFlight()
        {
            bool controlsReady = CanFly();
            string message = controlsReady ? ReleaseControls : RestoreControllers;
            if (notice != message)
            {
                notice = message;
                Present();
            }

            if (!controlsReady || !input.FlightNeutral())
            {
                drone.enabled = false;
                neutralTime = 0;
                return;
            }

            // Let the controller settle while frozen so a menu-navigation input cannot launch the drone.
            drone.enabled = true;
            drone.armed = false;
            neutralTime += Time.unscaledDeltaTime;
            if (neutralTime < .4f) return;

            drone.Body.isKinematic = false;
            if (phase == TutorialPhase.Paused)
            {
                drone.Body.linearVelocity = resumeVelocity;
                drone.Body.angularVelocity = resumeAngularVelocity;
            }
            drone.armed = resumeArmed;
            previous = drone.transform.position;
            phase = TutorialPhase.Flying;
            waitingForNeutral = false;
            Present();
        }

        void Choose(int index)
        {
            if (leaving || index < 0 || index >= hud.Options.Length) return;
            switch (hud.Options[index])
            {
                case ChooseAnotherLevel: Exit(showLevelSelection: true); break;
                case ReturnToMainMenu: Exit(showLevelSelection: false); break;
                case "Start flight":
                case "Resume": PrepareFlight(); break;
                case "Cancel": ShowMenu(phase); break;
                case "Restart level":
                case "Retry level": drone.ResetDrone(); break;
            }
        }

        void Exit(bool showLevelSelection)
        {
            string destination = launchMenuScene ?? mainMenuScene;
            int buildIndex = SceneUtility.GetBuildIndexByScenePath(destination);
            if (buildIndex < 0)
            {
                notice = "The main menu is unavailable in this build.";
                Present();
                return;
            }

            leaving = true;
            if (showLevelSelection) LevelSelectionNavigation.QueueReturn(destination);
            SceneManager.LoadSceneAsync(buildIndex, LoadSceneMode.Single);
        }

        void Present()
        {
            hud.Selected = selected;
            hud.Flying = phase == TutorialPhase.Flying;
            if (waitingForNeutral)
            {
                hud.Title = "READY TO FLY";
                hud.Body = notice;
                hud.Options = StartingOptions;
                return;
            }

            string progress = $"Gates {nextGate}/{gates.Length}   Time {elapsed:F1} s";
            switch (phase)
            {
                case TutorialPhase.Guide:
                    hud.Title = "Demo Level / COURSE BRIEFING";
                    hud.Body = "Fly through the highlighted gates in order. The timer starts when you move a flight control.\n\n" + Controls;
                    hud.Options = BriefingOptions;
                    break;
                case TutorialPhase.Flying:
                    hud.Title = "Demo Level";
                    hud.Body = progress + $"\nAltitude {Mathf.Max(0, drone.transform.position.y):F1} m   Speed {drone.Body.linearVelocity.magnitude:F1} m/s" +
                        "\nP / Start / Quest B: pause   Esc / Quest Menu: settings";
                    hud.Options = Array.Empty<string>();
                    break;
                case TutorialPhase.Paused:
                    hud.Title = "FLIGHT PAUSED";
                    hud.Body = progress + "\n\n" + Controls;
                    hud.Options = PauseOptions;
                    break;
                case TutorialPhase.Crashed:
                    hud.Title = "CRASH / CHOOSE RECOVERY";
                    hud.Body = progress + "\nRestart to fly the course from the first gate.";
                    hud.Options = CrashOptions;
                    break;
                case TutorialPhase.Complete:
                    hud.Title = "COURSE COMPLETE / Demo Level";
                    hud.Body = progress;
                    hud.Options = CompleteOptions;
                    break;
            }
            if (!string.IsNullOrEmpty(notice) && !hud.Flying) hud.Body += "\n\n" + notice;
        }

        void OnApplicationPause(bool paused)
        {
            if (paused && hud) PauseFlight("The headset paused. Choose Resume when ready.");
        }

        void OnApplicationFocus(bool focused)
        {
            if (!focused && !Application.isBatchMode && hud) PauseFlight("Application focus was lost. Choose Resume when ready.");
        }

        void OnDestroy()
        {
            input?.Dispose();
            if (drone) drone.ResetCourse -= ResetRun;
        }
    }
}
