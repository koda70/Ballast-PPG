using UnityEngine;

namespace Ballast
{
    public class BallastMod
    {
        public const string HudToggleKey = "ballast_toggle_hud";
        public const string ActiveToggleKey = "ballast_toggle_active";

        public static void OnLoad()
        {
            RegisterInputs();
        }

        public static void Main()
        {
            RegisterInputs();
            ModAPI.Register<BallastGovernor>();
        }

        private static void RegisterInputs()
        {
            if (!InputSystem.Has(HudToggleKey))
                ModAPI.RegisterInput("Ballast: Toggle Diagnostics HUD", HudToggleKey, KeyCode.F8);

            if (!InputSystem.Has(ActiveToggleKey))
                ModAPI.RegisterInput("Ballast: Pause / Resume (A/B Test)", ActiveToggleKey, KeyCode.F9);
        }
    }
}
