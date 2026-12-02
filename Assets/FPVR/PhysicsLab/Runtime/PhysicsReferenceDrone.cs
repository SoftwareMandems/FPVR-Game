using UnityEngine;

namespace FPVR.PhysicsLab
{
    [CreateAssetMenu(menuName = "FPVR/Physics Lab/Reference Drone")]
    public sealed class PhysicsReferenceDrone : ScriptableObject
    {
        [Tooltip("Manufacturer, model and build revision as flown.")]
        public string model;
        [Tooltip("Citation, document revision or lab record that supports the entered specifications.")]
        [TextArea] public string source;
        [Tooltip("All-up mass in kg, including the battery used in tests. Zero indicates unavailable.")]
        [Min(0)] public float massKg;
        [Tooltip("Overall width, height and length, in metres. Zero components indicate unavailable.")]
        public Vector3 dimensionsMetres;
        public string motorSpecifications;
        [Tooltip("Propeller diameter and pitch, in metres. Zero components indicate unavailable.")]
        public Vector2 propellerDiameterPitchMetres;
        [Tooltip("Measured or documented combined thrust in newtons. Zero indicates unavailable.")]
        [Min(0)] public float maximumThrustNewtons;
        [Tooltip("Documented thrust-to-weight ratio. Zero indicates unavailable.")]
        [Min(0)] public float thrustToWeightRatio;
        [Tooltip("Pitch, roll and yaw limits in degrees per second. Zero components indicate unavailable.")]
        public Vector3 maximumRatesDegreesPerSecond;
        [Tooltip("Flight controller revision, firmware, active flight mode and documented control rates.")]
        [TextArea] public string flightControllerConfiguration;
    }
}
