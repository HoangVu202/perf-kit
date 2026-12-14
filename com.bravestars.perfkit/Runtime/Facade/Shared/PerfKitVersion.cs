// Shared between the Unity package and the perfkit CLI (linked as source). No UnityEngine usage allowed here.
#nullable disable
namespace Bravestars.Perf
{
    /// <summary>Package and CLI share one version (one git tag for both). Keep in sync with package.json.</summary>
    public static class PerfKitVersion
    {
        public const string Value = "0.1.0";
    }
}
