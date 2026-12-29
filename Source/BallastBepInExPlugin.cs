using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Ballast
{
    [BepInPlugin("koda70.ballast.ppg", "Ballast", "2.6.0")]
    public class BallastBepInExPlugin : BaseUnityPlugin
    {
        private Harmony _harmony;

        private void Awake()
        {
            BallastRuntimePatches.InitAccessors();
            _harmony = new Harmony("koda70.ballast.ppg");
            _harmony.PatchAll(typeof(BallastWakePatches));
            _harmony.PatchAll(typeof(BallastRuntimePatches));
            BallastGovernor.RuntimeHooksActive = true;
            SceneManager.sceneLoaded += OnSceneLoaded;
            Logger.LogInfo("Ballast 2.6 by koda70 loaded.");
        }

        private void OnDestroy()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            BallastGovernor.RuntimeHooksActive = false;
            BallastRuntimePatches.ClearCaches();
            if (_harmony != null) _harmony.UnpatchSelf();
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            BallastRuntimePatches.ClearCaches();

            if (scene.name == "Main")
            {
                if (BallastGovernor.Instance == null)
                {
                    try { BallastMod.OnLoad(); } catch { }
                    GameObject go = new GameObject("BallastGovernor");
                    go.AddComponent<BallastGovernor>();
                    Logger.LogInfo("BallastGovernor 2.6 attached to Main scene.");
                }
            }
        }
    }

    internal static class BallastWakePatches
    {
        [HarmonyPatch(typeof(ExplosionCreator), "Explode", new Type[] { typeof(ExplosionCreator.ExplosionParameters) })]
        [HarmonyPrefix]
        private static void OnExplodeParams(ExplosionCreator.ExplosionParameters ex)
        {
            if (BallastGovernor.Instance == null) return;
            float r = Mathf.Clamp(ex.Range * 3.5f, 12f, 60f);
            BallastGovernor.Instance.WakeBodiesInRadius(ex.Position, r);
        }

        [HarmonyPatch(typeof(ExplosionCreator), "Explode", new Type[] { typeof(Vector3), typeof(float) })]
        [HarmonyPrefix]
        private static void OnExplodeSimple(Vector3 center, float force)
        {
            if (BallastGovernor.Instance == null) return;
            float r = Mathf.Clamp(12f + force * 1.5f, 12f, 55f);
            BallastGovernor.Instance.WakeBodiesInRadius(center, r);
        }

        [HarmonyPatch(typeof(ExplosionCreator), "CreateFragmentationExplosion", new Type[] { typeof(ExplosionCreator.ExplosionParameters) })]
        [HarmonyPrefix]
        private static void OnFragParams(ExplosionCreator.ExplosionParameters ex)
        {
            if (BallastGovernor.Instance == null) return;
            float r = Mathf.Clamp(ex.Range * 3.5f, 12f, 60f);
            BallastGovernor.Instance.WakeBodiesInRadius(ex.Position, r);
        }

        // Fixed in 2.6: muzzle flash pulse explosions (soundAndEffects=false, breakObjects=false) use tight radius instead of 12m
        [HarmonyPatch(typeof(ExplosionCreator), "CreatePulseExplosion", new Type[] { typeof(Vector3), typeof(float), typeof(float), typeof(bool), typeof(bool) })]
        [HarmonyPrefix]
        private static void OnPulseExplode(Vector3 position, float force, float range, bool soundAndEffects, bool breakObjects)
        {
            if (BallastGovernor.Instance == null) return;
            float r = (!soundAndEffects && !breakObjects)
                ? Mathf.Clamp(range * 1.5f, 1.5f, 6f)
                : Mathf.Clamp(Mathf.Max(range * 2.2f, 4f + force), 4f, 60f);
            BallastGovernor.Instance.WakeBodiesInRadius(position, r);
        }

        // 0-frame wake for dismemberment bleeders when a limb disconnects or disintegrates
        [HarmonyPatch(typeof(CirculationBehaviour), "ActOnJointBreak2D")]
        [HarmonyPostfix]
        private static void OnCirculationJointBreak(CirculationBehaviour __instance)
        {
            if (BallastGovernor.Instance == null || __instance == null || !__instance.IsDisconnected) return;
            LimbBehaviour limb = __instance.Limb;
            if (limb != null && limb.Person != null)
                BallastGovernor.Instance.WakeDismemberBleedersForPerson(limb.Person, limb);
        }

        [HarmonyPatch(typeof(CirculationBehaviour), "Disintegrate")]
        [HarmonyPostfix]
        private static void OnCirculationDisintegrate(CirculationBehaviour __instance)
        {
            if (BallastGovernor.Instance == null || __instance == null) return;
            LimbBehaviour limb = __instance.Limb;
            if (limb != null && limb.Person != null)
                BallastGovernor.Instance.WakeDismemberBleedersForPerson(limb.Person, limb);
        }
    }

    internal static class BallastRuntimePatches
    {
        private struct SkinStateCache
        {
            public float BurnProgress;
            public float BurnIntensity;
            public float AcidProgress;
            public float RottenProgress;
            public float Charge;
            public float Temperature;
            public float TotalLiquid;
            public int LiquidCount;
            public int LastFrame;
        }

        private struct PinScaleCache
        {
            public Vector3 LossyScale;
            public Vector2 LocalAnchor;
        }

        private struct BreakForceCache
        {
            public float BaseForce;
            public float BurnA;
            public float BurnB;
        }

        private struct FragilityCache
        {
            public float BreakThreshold;
            public float Rotten;
            public float FragMult;
            public float Mass;
            public float NegTemp;
        }

        private struct WireEndpointCache
        {
            public Vector3 PointA;
            public Vector3 PointB;
            public float Distance;
            public int VertexCount;
        }

        private static readonly Dictionary<int, SkinStateCache> _skinCache = new Dictionary<int, SkinStateCache>(1024);
        private static readonly Dictionary<int, PinScaleCache> _pinScaleCache = new Dictionary<int, PinScaleCache>(512);
        private static readonly Dictionary<int, BreakForceCache> _breakForceCache = new Dictionary<int, BreakForceCache>(1024);
        private static readonly Dictionary<int, FragilityCache> _fragilityCache = new Dictionary<int, FragilityCache>(1024);
        private static readonly Dictionary<int, WireEndpointCache> _wireParabolaCache = new Dictionary<int, WireEndpointCache>(1024);
        private static readonly HashSet<int> _activeFireMaps = new HashSet<int>();
        private static readonly HashSet<int> _cleanEnergyWires = new HashSet<int>();

        private static int _slideAudioFrame = -1;
        private static int _slideAudioActiveCount = 0;

        private static int _clipFrame = -1;
        private static int _clipQuietCount = 0;
        private static int _clipLoudCount = 0;

        private static int _fancyTick = -1;
        private static int _fancyBudget = 0;

        private static int _hoverMouseFrame = -1;
        private static Vector3 _hoverLastMousePos = Vector3.zero;
        private static bool _hoverMouseStationary = false;

        private static Func<FancyBloodSplatController, int> _getFancyBloodCount;
        private static Func<LocalFirePropagationMap, PhysicalBehaviour> _fireMapPhysRef;
        private static Func<SteelBindingBehaviour, float> _steelBreakBufRef;
        private static Func<UseWireBehaviour, float> _useWireBreakBufRef;
        private static Func<SpringCableBehaviour, float> _springInitBreakRef;
        private static Func<PinBehaviour, float> _pinInitBreakRef;
        private static Func<GForceMeasureBehaviour, Rigidbody2D> _gforceRbRef;
        private static Func<GForceMeasureBehaviour, Vector2> _gforceVelRef;
        private static Func<GForceMeasureBehaviour, Vector2> _gforceSustRef;
        private static Func<PhysicalBehaviour, bool> _physShowOutlineRef;
        private static Func<PhysicalBehaviour, ParticleSystem> _physFirePsRef;
        private static Func<PhysicalBehaviour, ParticleSystem> _physChargedPsRef;
        private static Func<PhysicalBehaviour, ParticleSystem> _physSmokePsRef;
        private static Action<BloodContainer, bool> _bcSetShouldDelete;
        private static Func<SkinMaterialHandler, float> _skinSmoothBurnRef;
        private static Func<SkinMaterialHandler, Color> _skinBloodColorRef;
        private static FieldInfo _steelStressField;

        private static Func<T, F> BuildFieldGetter<T, F>(string fieldName)
        {
            try
            {
                FieldInfo fi = typeof(T).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
                if (fi == null || fi.FieldType != typeof(F)) return null;
                DynamicMethod dm = new DynamicMethod(
                    "Ballast_Get_" + typeof(T).Name + "_" + fieldName,
                    typeof(F),
                    new Type[] { typeof(T) },
                    typeof(T),
                    true);
                ILGenerator il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, fi);
                il.Emit(OpCodes.Ret);
                return (Func<T, F>)dm.CreateDelegate(typeof(Func<T, F>));
            }
            catch { return null; }
        }

        private static Action<T, F> BuildFieldSetter<T, F>(string fieldName)
        {
            try
            {
                FieldInfo fi = typeof(T).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
                if (fi == null || fi.FieldType != typeof(F)) return null;
                DynamicMethod dm = new DynamicMethod(
                    "Ballast_Set_" + typeof(T).Name + "_" + fieldName,
                    typeof(void),
                    new Type[] { typeof(T), typeof(F) },
                    typeof(T),
                    true);
                ILGenerator il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Stfld, fi);
                il.Emit(OpCodes.Ret);
                return (Action<T, F>)dm.CreateDelegate(typeof(Action<T, F>));
            }
            catch { return null; }
        }

        public static void InitAccessors()
        {
            if (_getFancyBloodCount == null)
            {
                try
                {
                    FieldInfo fi = typeof(FancyBloodSplatController).GetField("particles", BindingFlags.NonPublic | BindingFlags.Instance);
                    if (fi != null)
                    {
                        PropertyInfo countProp = fi.FieldType.GetProperty("Count", BindingFlags.Public | BindingFlags.Instance);
                        MethodInfo countGetter = countProp != null ? countProp.GetGetMethod() : null;
                        if (countGetter != null)
                        {
                            DynamicMethod dm = new DynamicMethod(
                                "Ballast_GetFancyBloodParticleCount",
                                typeof(int),
                                new Type[] { typeof(FancyBloodSplatController) },
                                typeof(FancyBloodSplatController),
                                true);
                            ILGenerator il = dm.GetILGenerator();
                            Label notNull = il.DefineLabel();
                            il.Emit(OpCodes.Ldarg_0);
                            il.Emit(OpCodes.Ldfld, fi);
                            il.Emit(OpCodes.Dup);
                            il.Emit(OpCodes.Brtrue_S, notNull);
                            il.Emit(OpCodes.Pop);
                            il.Emit(OpCodes.Ldc_I4_0);
                            il.Emit(OpCodes.Ret);
                            il.MarkLabel(notNull);
                            il.Emit(OpCodes.Callvirt, countGetter);
                            il.Emit(OpCodes.Ret);
                            _getFancyBloodCount = (Func<FancyBloodSplatController, int>)dm.CreateDelegate(typeof(Func<FancyBloodSplatController, int>));
                        }
                    }
                }
                catch { _getFancyBloodCount = null; }
            }

            if (_fireMapPhysRef == null) _fireMapPhysRef = BuildFieldGetter<LocalFirePropagationMap, PhysicalBehaviour>("phys");
            if (_steelBreakBufRef == null) _steelBreakBufRef = BuildFieldGetter<SteelBindingBehaviour, float>("breakForceBuffer");
            if (_useWireBreakBufRef == null) _useWireBreakBufRef = BuildFieldGetter<UseWireBehaviour, float>("breakForceBuffer");
            if (_springInitBreakRef == null) _springInitBreakRef = BuildFieldGetter<SpringCableBehaviour, float>("initialBreakForce");
            if (_pinInitBreakRef == null) _pinInitBreakRef = BuildFieldGetter<PinBehaviour, float>("initialBreakForce");
            if (_gforceRbRef == null) _gforceRbRef = BuildFieldGetter<GForceMeasureBehaviour, Rigidbody2D>("rb");
            if (_gforceVelRef == null) _gforceVelRef = BuildFieldGetter<GForceMeasureBehaviour, Vector2>("velocity");
            if (_gforceSustRef == null) _gforceSustRef = BuildFieldGetter<GForceMeasureBehaviour, Vector2>("sustainedAcceleration");
            if (_physShowOutlineRef == null) _physShowOutlineRef = BuildFieldGetter<PhysicalBehaviour, bool>("showOutline");
            if (_physFirePsRef == null) _physFirePsRef = BuildFieldGetter<PhysicalBehaviour, ParticleSystem>("FireParticleSystem");
            if (_physChargedPsRef == null) _physChargedPsRef = BuildFieldGetter<PhysicalBehaviour, ParticleSystem>("ChargedParticleSystem");
            if (_physSmokePsRef == null) _physSmokePsRef = BuildFieldGetter<PhysicalBehaviour, ParticleSystem>("SmokeParticleSystem");
            if (_bcSetShouldDelete == null) _bcSetShouldDelete = BuildFieldSetter<BloodContainer, bool>("shouldDeleteEmptyEntries");
            if (_skinSmoothBurnRef == null) _skinSmoothBurnRef = BuildFieldGetter<SkinMaterialHandler, float>("smoothBurnIntensity");
            if (_skinBloodColorRef == null) _skinBloodColorRef = BuildFieldGetter<SkinMaterialHandler, Color>("bloodColor");
            if (_steelStressField == null)
            {
                try { _steelStressField = typeof(SteelBindingBehaviour).GetField("stress", BindingFlags.NonPublic | BindingFlags.Static); }
                catch { _steelStressField = null; }
            }
        }

        public static void ClearCaches()
        {
            _skinCache.Clear();
            _pinScaleCache.Clear();
            _breakForceCache.Clear();
            _fragilityCache.Clear();
            _wireParabolaCache.Clear();
            _activeFireMaps.Clear();
            _cleanEnergyWires.Clear();

            _slideAudioFrame = -1;
            _slideAudioActiveCount = 0;
            _clipFrame = -1;
            _clipQuietCount = 0;
            _clipLoudCount = 0;
            _fancyTick = -1;
            _fancyBudget = 0;
            _hoverMouseFrame = -1;
            _hoverMouseStationary = false;
        }

        // Fixed in 2.6: widened calm window (5..65 C) below burn threshold (70 C) and above freeze (0 C)
        private static bool IsCalmTemperature(PhysicalBehaviour pb)
        {
            if (!pb.SimulateTemperature) return true;
            float t = pb.Temperature;
            return t > 5f && t < 65f;
        }

        // 0. Guard PhysicalBehaviour.OnDisable during Ballast Deep-Freeze so empty Collision2D is never broadcast to neighbors/3rd-party mods
        [HarmonyPatch(typeof(PhysicalBehaviour), "OnDisable")]
        [HarmonyPrefix]
        private static bool OnPhysicalOnDisable(PhysicalBehaviour __instance)
        {
            if (BallastGovernor.ActiveAndLoaded && BallastGovernor.IsPhysFrozen(__instance.GetInstanceID()))
                return false;
            return true;
        }

        // 1. Skip PhysicalBehaviour.ManagedFixedUpdate on deeply-frozen dead limbs; throttle sleeping calm bodies under load
        [HarmonyPatch(typeof(PhysicalBehaviour), "ManagedFixedUpdate")]
        [HarmonyPrefix]
        private static bool OnPhysicalManagedFixedUpdate(PhysicalBehaviour __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded) return true;
            int id = __instance.GetInstanceID();

            if (BallastGovernor.IsPhysFrozen(id))
            {
                if (__instance.OnFire || __instance.Charge >= 0.05f || __instance.beingHeldByGripper ||
                    __instance.IsBeingStabbed || (__instance.penetrations != null && __instance.penetrations.Count > 0) ||
                    (__instance.SlashConnections != null && __instance.SlashConnections.Count > 0))
                {
                    return true;
                }
                return false;
            }

            if (BallastGovernor.LivePressure > 0.25f)
            {
                Rigidbody2D rb = __instance.rigidbody;
                if (rb != null && rb.IsSleeping() &&
                    !__instance.OnFire &&
                    __instance.Charge <= 0.01f &&
                    !__instance.IsUnderWater &&
                    !__instance.beingHeldByGripper &&
                    !__instance.IsBeingStabbed &&
                    (__instance.penetrations == null || __instance.penetrations.Count == 0) &&
                    (__instance.SlashConnections == null || __instance.SlashConnections.Count == 0) &&
                    IsCalmTemperature(__instance))
                {
                    return (((id ^ BallastGovernor.PhysicsFixedTick) & 3) == 0);
                }
            }

            return true;
        }

        // 1b. Skip PhysicalBehaviour.ManagedUpdate on deeply-frozen calm dead limbs & wake stopped Fire/Charged/Smoke PS on re-activation
        [HarmonyPatch(typeof(PhysicalBehaviour), "ManagedUpdate")]
        [HarmonyPrefix]
        private static bool OnPhysicalManagedUpdate(PhysicalBehaviour __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded) return true;

            if (BallastGovernor.IsPhysFrozen(__instance.GetInstanceID()))
            {
                if (__instance.OnFire || __instance.Charge >= 0.05f || __instance.beingHeldByGripper ||
                    __instance.IsBeingStabbed || __instance.Wetness > 0.01f ||
                    (__instance.penetrations != null && __instance.penetrations.Count > 0) ||
                    (__instance.SlashConnections != null && __instance.SlashConnections.Count > 0))
                {
                    return true;
                }

                AudioSource mainAudio = __instance.MainAudioSource;
                if (mainAudio != null && mainAudio.isPlaying) return true;
                AudioSource slideAudio = __instance.slidingAudioSource;
                if (slideAudio != null && slideAudio.isPlaying) return true;

                return false;
            }

            // Ensure Fire/Charged/Smoke ParticleSystems stopped while idle immediately resume if re-ignited or re-charged
            // With LocalFirePropagationMap, vanilla emits fire particles down to BurnIntensity > 0.01f.
            float fireResumeThresh = __instance.LocalFirePropagationMap != null ? 0.01f : 0.05f;
            if (__instance.BurnIntensity > fireResumeThresh && _physFirePsRef != null)
            {
                ParticleSystem fps = _physFirePsRef(__instance);
                if (fps != null && !fps.isPlaying) fps.Play(false);
            }
            if (__instance.Charge > 0.001f)
            {
                if (_physChargedPsRef != null)
                {
                    ParticleSystem cps = _physChargedPsRef(__instance);
                    if (cps != null && !cps.isPlaying) cps.Play(false);
                }
                if (_physSmokePsRef != null && __instance.Charge * __instance.FinalFlammability > 0.001f)
                {
                    ParticleSystem sps = _physSmokePsRef(__instance);
                    if (sps != null && !sps.isPlaying) sps.Play(false);
                }
            }

            return true;
        }

        // 1c. Skip PhysicalBehaviour.ManagedLateUpdate on deeply-frozen Kinematic limbs (velocity is always zero)
        [HarmonyPatch(typeof(PhysicalBehaviour), "ManagedLateUpdate")]
        [HarmonyPrefix]
        private static bool OnPhysicalManagedLateUpdate(PhysicalBehaviour __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded) return true;
            return !BallastGovernor.IsPhysFrozen(__instance.GetInstanceID());
        }

        // 2. Throttle redundant OnCollisionStayWithoutSleep (GetContacts) with widened calm temperature & pressure-aware scaling
        //    Always preserves 50 Hz for OnFire and bladed SlashColliders.
        [HarmonyPatch(typeof(PhysicalBehaviour), "OnCollisionStayWithoutSleep")]
        [HarmonyPrefix]
        private static bool OnCollisionStayWithoutSleepPrefix(PhysicalBehaviour __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded) return true;
            float p = BallastGovernor.LivePressure;
            if (p <= 0.12f) return true;

            if (__instance.OnFire) return true;
            if (__instance.SlashColliders != null && __instance.SlashColliders.Length > 0) return true;

            bool calmTemp = IsCalmTemperature(__instance);
            bool charged = __instance.Charge > 0.01f;

            Rigidbody2D rb = __instance.rigidbody;
            float velSq = 0f;
            if (rb != null)
            {
                Vector2 v = rb.velocity;
                velSq = v.x * v.x + v.y * v.y;
            }

            if (!calmTemp || charged || velSq > 4.0f)
            {
                // Under heavy overload (>0.45), allow gentle 2x throttling on charged/moderate-speed contacts (keep hot/cold 50 Hz)
                if (p > 0.45f && calmTemp && velSq <= 16.0f)
                    return (((__instance.GetInstanceID() ^ BallastGovernor.PhysicsFixedTick) & 1) == 0);
                return true;
            }

            int mask = p > 0.45f ? 7 : 3;
            return (((__instance.GetInstanceID() ^ BallastGovernor.PhysicsFixedTick) & mask) == 0);
        }

        // 3. Throttle healthy, uninjured, full-pure-blood living CirculationBehaviour.FixedUpdate under load
        [HarmonyPatch(typeof(CirculationBehaviour), "FixedUpdate")]
        [HarmonyPrefix]
        private static bool OnCirculationFixedUpdate(CirculationBehaviour __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded || BallastGovernor.LivePressure <= 0.12f) return true;

            if (!__instance.IsDisconnected &&
                __instance.BleedingPointCount == 0 &&
                __instance.InternalBleedingIntensity <= 0.001f &&
                __instance.BleedingRate <= 0.001f &&
                __instance.ArtificialHeartbeat <= 0.001f &&
                __instance.TotalLiquidAmount >= 0.95f &&
                __instance.LiquidDistribution != null &&
                __instance.LiquidDistribution.Count <= 1)
            {
                LimbBehaviour limb = __instance.Limb;
                if (limb != null && limb.PhysicalBehaviour != null &&
                    !limb.PhysicalBehaviour.OnFire &&
                    limb.PhysicalBehaviour.Charge < 0.05f &&
                    Mathf.Abs(limb.InternalTemperature - limb.BodyTemperature) < 2.0f)
                {
                    int stride = BallastGovernor.LivePressure > 0.50f ? 6 : 4;
                    int hash = (__instance.GetInstanceID() + BallastGovernor.PhysicsFixedTick) & 0x7FFFFFFF;
                    return (hash % stride) == 0;
                }
            }
            return true;
        }

        // 4. Throttle healthy single-liquid limb BloodContainer.Update under load
        [HarmonyPatch(typeof(BloodContainer), "Update")]
        [HarmonyPrefix]
        private static bool OnBloodContainerUpdate(BloodContainer __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded || BallastGovernor.LivePressure <= 0.15f) return true;

            CirculationBehaviour cb = __instance as CirculationBehaviour;
            if (cb == null) return true;

            if (!cb.IsDisconnected &&
                cb.BleedingPointCount == 0 &&
                cb.BleedingRate <= 0.001f &&
                cb.TotalLiquidAmount >= 0.95f &&
                cb.LiquidDistribution != null &&
                cb.LiquidDistribution.Count <= 1 &&
                cb.Pressure == BloodContainer.PressureDirection.None)
            {
                int hash = (__instance.GetInstanceID() + Time.frameCount) & 0x7FFFFFFF;
                return (hash & 3) == 0;
            }
            return true;
        }

        // 4b. Safe no-op fast-path for BloodContainer.DeleteEmptyLiquidEntries: iterate 1-2 entries in LiquidDistribution instead of ~46 Liquid.LiquidSet
        [HarmonyPatch(typeof(BloodContainer), "DeleteEmptyLiquidEntries")]
        [HarmonyPrefix]
        private static bool OnDeleteEmptyLiquidEntries(BloodContainer __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded || _bcSetShouldDelete == null) return true;
            Dictionary<Liquid, BloodContainer.RefFloat> dist = __instance.LiquidDistribution;
            if (dist == null || dist.Count == 0)
            {
                _bcSetShouldDelete(__instance, false);
                return false;
            }

            foreach (var kv in dist)
            {
                BloodContainer.RefFloat rf = kv.Value;
                if (rf != null && rf.Raw <= 0.02f && (rf.Raw <= float.Epsilon || rf.HasDecreased() || !rf.HasChanged()))
                    return true; // Rare removal path: let vanilla run OnLiquidExit + TotalLiquidAmount adjustment
            }

            _bcSetShouldDelete(__instance, false);
            foreach (var kv in dist)
            {
                if (kv.Value != null)
                    kv.Value.Previous = kv.Value.Raw;
            }
            return false;
        }

        // 4c. Safe no-op for CirculationBehaviour.DiffuseToLimb when both limbs have the same single liquid at nearly equal levels
        [HarmonyPatch(typeof(CirculationBehaviour), "DiffuseToLimb")]
        [HarmonyPrefix]
        private static bool OnDiffuseToLimb(CirculationBehaviour __instance, LimbBehaviour other)
        {
            if (!BallastGovernor.ActiveAndLoaded || other == null) return true;
            CirculationBehaviour otherCb = other.CirculationBehaviour;
            if (otherCb == null) return true;

            Dictionary<Liquid, BloodContainer.RefFloat> dA = __instance.LiquidDistribution;
            Dictionary<Liquid, BloodContainer.RefFloat> dB = otherCb.LiquidDistribution;
            if (dA != null && dB != null && dA.Count == 1 && dB.Count == 1 &&
                Mathf.Abs(__instance.TotalLiquidAmount - otherCb.TotalLiquidAmount) < 0.005f)
            {
                Liquid liqA = null;
                foreach (var kv in dA) { liqA = kv.Key; break; }
                if (liqA != null && dB.ContainsKey(liqA))
                    return false;
            }
            return true;
        }

        // 5. Dirty-check SkinMaterialHandler.OnWillRenderObject
        [HarmonyPatch(typeof(SkinMaterialHandler), "OnWillRenderObject")]
        [HarmonyPrefix]
        private static bool OnSkinWillRender(SkinMaterialHandler __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded || BallastGovernor.LivePressure <= 0.08f) return true;

            LimbBehaviour limb = __instance.limb;
            if (limb == null || limb.PhysicalBehaviour == null || limb.CirculationBehaviour == null) return true;

            PhysicalBehaviour pb = limb.PhysicalBehaviour;
            CirculationBehaviour cb = limb.CirculationBehaviour;

            float burnP = pb.BurnProgress;
            float burnI = pb.BurnIntensity;

            // Do not skip frame while smoothBurnIntensity or bloodColor are still converging toward targets
            if (_skinSmoothBurnRef != null && limb.SpeciesIdentity != "Android")
            {
                if (Mathf.Abs(_skinSmoothBurnRef(__instance) - burnI) > 0.002f)
                    return true;
            }
            if (_skinBloodColorRef != null)
            {
                Color curBlood = _skinBloodColorRef(__instance);
                Color targetBlood = cb.GetComputedColor(limb.GetOriginalBloodType().Color);
                float tr = Mathf.Clamp01(targetBlood.r);
                float tg = Mathf.Clamp01(targetBlood.g);
                float tb = Mathf.Clamp01(targetBlood.b);
                if (Mathf.Abs(curBlood.r - tr) > 0.005f ||
                    Mathf.Abs(curBlood.g - tg) > 0.005f ||
                    Mathf.Abs(curBlood.b - tb) > 0.005f)
                {
                    return true;
                }
            }

            float acidP = __instance.AcidProgress;
            float rotP = __instance.RottenProgress;
            float charge = pb.Charge;
            float temp = pb.Temperature;
            float totalLiq = cb.TotalLiquidAmount;
            int liqCount = cb.LiquidDistribution != null ? cb.LiquidDistribution.Count : 0;
            int frame = Time.frameCount;

            int id = __instance.GetInstanceID();
            SkinStateCache prev;
            if (_skinCache.TryGetValue(id, out prev))
            {
                bool unchanged =
                    Mathf.Abs(prev.BurnProgress - burnP) < 0.002f &&
                    Mathf.Abs(prev.BurnIntensity - burnI) < 0.005f &&
                    Mathf.Abs(prev.AcidProgress - acidP) < 0.002f &&
                    Mathf.Abs(prev.RottenProgress - rotP) < 0.002f &&
                    Mathf.Abs(prev.Charge - charge) < 0.05f &&
                    Mathf.Abs(prev.Temperature - temp) < 0.5f &&
                    Mathf.Abs(prev.TotalLiquid - totalLiq) < 0.01f &&
                    prev.LiquidCount == liqCount;

                if (unchanged && (frame - prev.LastFrame) < 12 && (frame - prev.LastFrame) >= 0)
                    return false;
            }
            else if (_skinCache.Count > 4096)
            {
                _skinCache.Clear();
            }

            prev.BurnProgress = burnP;
            prev.BurnIntensity = burnI;
            prev.AcidProgress = acidP;
            prev.RottenProgress = rotP;
            prev.Charge = charge;
            prev.Temperature = temp;
            prev.TotalLiquid = totalLiq;
            prev.LiquidCount = liqCount;
            prev.LastFrame = frame;
            _skinCache[id] = prev;
            return true;
        }

        // 5b. Exact no-op short-circuits for SkinMaterialHandler.Update & LateUpdate (2.6: checks currentDamagePointCount == 0)
        [HarmonyPatch(typeof(SkinMaterialHandler), "Update")]
        [HarmonyPrefix]
        private static bool OnSkinUpdate(SkinMaterialHandler __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded) return true;
            LimbBehaviour limb = __instance.limb;
            if (limb == null || limb.PhysicalBehaviour == null) return true;

            if (limb.PhysicalBehaviour.victimPenetrations != null && limb.PhysicalBehaviour.victimPenetrations.Count > 0)
                return true;

            bool needsHeal = !limb.IsZombie && limb.IsConsideredAlive && __instance.currentDamagePointCount > 0 &&
                UserPreferenceManager.Current != null && UserPreferenceManager.Current.AutoHealWounds;
            return needsHeal;
        }

        [HarmonyPatch(typeof(SkinMaterialHandler), "LateUpdate")]
        [HarmonyPrefix]
        private static bool OnSkinLateUpdate(SkinMaterialHandler __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded) return true;
            if (!__instance.ShouldRot) return false;
            LimbBehaviour limb = __instance.limb;
            if (limb == null) return true;
            if (limb.Health >= 0.05f && (!limb.IsZombie || __instance.RottenProgress >= 0.5f))
                return false;
            return true;
        }

        // 6. Suppress low-velocity micro-jitter sliding callbacks & FMOD virtual channel starvation
        [HarmonyPatch(typeof(PhysicalBehaviour), "OnCollisionStay2D")]
        [HarmonyPrefix]
        private static bool OnPhysicalCollisionStay(PhysicalBehaviour __instance, Collision2D collision)
        {
            if (!BallastGovernor.ActiveAndLoaded) return true;
            if (BallastGovernor.IsPhysFrozen(__instance.GetInstanceID())) return false;
            if (BallastGovernor.LivePressure <= 0.15f) return true;
            if (collision != null && collision.relativeVelocity.sqrMagnitude < 0.16f)
            {
                if (__instance.slidingAudioSource != null && __instance.slidingAudioSource.isPlaying)
                    __instance.slidingAudioSource.Stop();
                return false;
            }
            return true;
        }

        // 7. Short-circuit frozen/kinematic sliding audio & cap concurrent sliding AudioSource voices under load
        [HarmonyPatch(typeof(PhysicalBehaviour), "HandleSlidingSounds")]
        [HarmonyPrefix]
        private static bool OnHandleSlidingSounds(PhysicalBehaviour __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded) return true;

            AudioSource src = __instance.slidingAudioSource;
            if (src == null) return false;

            if (BallastGovernor.IsPhysFrozen(__instance.GetInstanceID()) ||
                (__instance.rigidbody != null && __instance.rigidbody.bodyType == RigidbodyType2D.Kinematic))
            {
                if (!src.isPlaying && !src.enabled)
                    return false;
            }

            if (BallastGovernor.LivePressure <= 0.30f) return true;

            int frame = Time.frameCount;
            if (_slideAudioFrame != frame)
            {
                _slideAudioFrame = frame;
                _slideAudioActiveCount = 0;
            }

            if (src.isPlaying || src.enabled)
            {
                if (_slideAudioActiveCount >= 8)
                {
                    if (src.isPlaying) src.Stop();
                    if (src.enabled) src.enabled = false;
                    return false;
                }
                _slideAudioActiveCount++;
            }
            else if (_slideAudioActiveCount >= 8)
            {
                return false;
            }

            return true;
        }

        // 7b. Voice cap on PhysicalBehaviour.PlayClipOnce(AudioClip, float) under heavy load (saves 1.5-3ms/f & prevents FMOD distortion)
        [HarmonyPatch(typeof(PhysicalBehaviour), "PlayClipOnce", new Type[] { typeof(AudioClip), typeof(float) })]
        [HarmonyPrefix]
        private static bool OnPlayClipOnce(float volume)
        {
            if (!BallastGovernor.ActiveAndLoaded || BallastGovernor.LivePressure <= 0.25f) return true;

            int frame = Time.frameCount;
            if (_clipFrame != frame)
            {
                _clipFrame = frame;
                _clipQuietCount = 0;
                _clipLoudCount = 0;
            }

            if (volume >= 0.75f)
            {
                if (_clipLoudCount >= 18) return false;
                _clipLoudCount++;
                return true;
            }

            if (_clipQuietCount >= 10) return false;
            _clipQuietCount++;
            return true;
        }

        // 8. Skip LimbBehaviour.OnCollisionStay2D on frozen dead limbs with negligible relative velocity
        [HarmonyPatch(typeof(LimbBehaviour), "OnCollisionStay2D")]
        [HarmonyPrefix]
        private static bool OnLimbCollisionStay(LimbBehaviour __instance, Collision2D collision)
        {
            if (!BallastGovernor.ActiveAndLoaded || BallastGovernor.LivePressure <= 0.15f) return true;
            if (!__instance.IsConsideredAlive && __instance.PhysicalBehaviour != null &&
                BallastGovernor.IsPhysFrozen(__instance.PhysicalBehaviour.GetInstanceID()) &&
                collision != null && collision.relativeVelocity.sqrMagnitude < 0.25f)
            {
                return false;
            }
            return true;
        }

        // 8b. Exact dirty-check for LimbBehaviour.SetJointFragility (includes BreakingThreshold & isDisintegrated!)
        [HarmonyPatch(typeof(LimbBehaviour), "SetJointFragility")]
        [HarmonyPrefix]
        private static bool OnSetJointFragility(LimbBehaviour __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded) return true;
            if (!__instance.HasJoint) return false;

            PhysicalBehaviour pb = __instance.PhysicalBehaviour;
            if (pb == null || pb.isDisintegrated) return true;

            SkinMaterialHandler skin = __instance.SkinMaterialHandler;
            if (skin == null) return true;

            float bt = __instance.BreakingThreshold;
            float rot = skin.RottenProgress;
            float fm = UserPreferenceManager.Current != null ? UserPreferenceManager.Current.FragilityMultiplier : 1f;
            float mass = pb.rigidbody != null ? pb.rigidbody.mass : 1f;
            float negTemp = (!__instance.IsAndroid && pb.Temperature < 0f) ? pb.Temperature : 0f;

            int id = __instance.GetInstanceID();
            FragilityCache prev;
            if (_fragilityCache.TryGetValue(id, out prev))
            {
                if (prev.BreakThreshold == bt &&
                    Mathf.Abs(prev.Rotten - rot) < 0.002f &&
                    prev.FragMult == fm &&
                    Mathf.Abs(prev.Mass - mass) < 0.001f &&
                    Mathf.Abs(prev.NegTemp - negTemp) < 0.5f)
                {
                    return false;
                }
            }
            else if (_fragilityCache.Count > 4096)
            {
                _fragilityCache.Clear();
            }

            prev.BreakThreshold = bt;
            prev.Rotten = rot;
            prev.FragMult = fm;
            prev.Mass = mass;
            prev.NegTemp = negTemp;
            _fragilityCache[id] = prev;
            return true;
        }

        // 9. Fast-path BleedingParticleBehaviour.Update: 0% overhead on active wounds, stop & throttle idle bleeders
        [HarmonyPatch(typeof(BleedingParticleBehaviour), "Update")]
        [HarmonyPrefix]
        private static bool OnBleedingParticleUpdate(BleedingParticleBehaviour __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded) return true;

            CirculationBehaviour cb = __instance.CirculationBehaviour;
            if (cb == null) return true;

            // Fast early-return when actively bleeding so Fancy=OFF combat has zero overhead
            float rate = __instance.IsOnlyForInternalBleeding ? cb.InternalBleedingIntensity : cb.BleedingRate;
            if ((__instance.PushingTo == null || __instance.PushingTo.IsDisconnected) && rate > 0.05f && cb.ScaledLiquidAmount > 0.05f)
            {
                ParticleSystem ps = __instance.BloodParticleSystem;
                if (ps != null && !ps.isPlaying)
                    ps.Play(false);
                return true;
            }

            // Not actively bleeding: stop empty ParticleSystem once particles clear, then throttle checks
            ParticleSystem bps = __instance.BloodParticleSystem;
            if (bps != null && bps.isPlaying && bps.particleCount == 0)
            {
                var em = bps.emission;
                em.rateOverTimeMultiplier = 0f;
                em.enabled = false;
                bps.Stop(false, ParticleSystemStopBehavior.StopEmitting);
                if (__instance.BloodSplatController != null)
                    __instance.BloodSplatController.SpawningChance = 0f;
            }

            if (bps == null || !bps.isPlaying)
            {
                int hash = (__instance.GetInstanceID() + Time.frameCount) & 0x7FFFFFFF;
                return (hash % 12) == 0;
            }

            return true;
        }

        // 10. Under severe overload, smoothly reduce redundant LimbBehaviour.ManagedFixedUpdate frequency on calm limbs
        [HarmonyPatch(typeof(LimbBehaviour), "ManagedFixedUpdate")]
        [HarmonyPrefix]
        private static bool OnLimbManagedFixedUpdate(LimbBehaviour __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded) return true;
            float p = BallastGovernor.LivePressure;
            if (p <= 0.45f) return true;

            PhysicalBehaviour pb = __instance.PhysicalBehaviour;
            if (pb == null || pb.OnFire || pb.Charge >= 0.1f || pb.beingHeldByGripper || pb.IsUnderWater || pb.IsBeingStabbed)
                return true;

            Rigidbody2D rb = pb.rigidbody;
            if (rb == null) return true;

            Vector2 vel = rb.velocity;
            if (vel.x * vel.x + vel.y * vel.y > 2.5f || Mathf.Abs(rb.angularVelocity) > 40f)
                return true;

            int id = __instance.GetInstanceID();
            int tick = BallastGovernor.PhysicsFixedTick;

            if (pb.spriteRenderer != null && !pb.spriteRenderer.isVisible)
                return (((id + tick) & 1) == 0);

            if (p > 0.55f)
                return (((id + tick) & 0x7FFFFFFF) % 3) != 0;

            return true;
        }

        // 11. Mathematical no-op short-circuits for TransferEnergyFixedRate & AverageTemperature
        [HarmonyPatch(typeof(Utils), "TransferEnergyFixedRate")]
        [HarmonyPrefix]
        private static bool OnTransferEnergyFixedRate(PhysicalBehaviour a, PhysicalBehaviour b)
        {
            if (!BallastGovernor.ActiveAndLoaded || BallastGovernor.LivePressure <= 0.10f) return true;
            if (a != null && b != null && a.charge <= 0.0001f && b.charge <= 0.0001f)
                return false;
            return true;
        }

        [HarmonyPatch(typeof(Utils), "AverageTemperature")]
        [HarmonyPrefix]
        private static bool OnAverageTemperature(PhysicalBehaviour a, PhysicalBehaviour b)
        {
            if (!BallastGovernor.ActiveAndLoaded || BallastGovernor.LivePressure <= 0.10f) return true;
            if (a != null && b != null && Mathf.Abs(a.Temperature - b.Temperature) < 0.02f)
                return false;
            return true;
        }

        // 12. Fixed & budgeted FancyBloodSplatController.FixedUpdate (huge combat FPS win when FancyEffects=ON)
        [HarmonyPatch(typeof(FancyBloodSplatController), "FixedUpdate")]
        [HarmonyPrefix]
        private static bool OnFancyBloodFixedUpdate(FancyBloodSplatController __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded || _getFancyBloodCount == null) return true;

            int cnt = _getFancyBloodCount(__instance);
            if (cnt == 0)
            {
                if (!__instance.Continuous && !__instance.DestroyWhenNoParticles)
                    return false;
                if (__instance.Continuous && __instance.SpawningChance <= 0.0001f)
                    return false;
            }

            float p = BallastGovernor.LivePressure;
            if (p > 0.25f)
            {
                int tick = BallastGovernor.PhysicsFixedTick;
                if (_fancyTick != tick)
                {
                    _fancyTick = tick;
                    _fancyBudget = 0;
                }

                if (cnt == 0 && _fancyBudget > 100)
                    return false;

                int stride = p > 0.55f ? 3 : 2;
                int hash = (__instance.GetInstanceID() + tick) & 0x7FFFFFFF;
                if ((hash % stride) != 0)
                    return false;

                _fancyBudget += (cnt > 0 ? cnt : 1);
            }

            return true;
        }

        // 12b. Local-space DecalControllerBehaviour.IsNearOtherDecal (eliminates O(N) native TransformPoint calls in combat)
        [HarmonyPatch(typeof(DecalControllerBehaviour), "IsNearOtherDecal")]
        [HarmonyPrefix]
        private static bool OnIsNearOtherDecal(DecalControllerBehaviour __instance, Vector2 localPosition, ref bool __result)
        {
            if (!BallastGovernor.ActiveAndLoaded || __instance.DecalDescriptor == null) return true;
            List<Vector2> list = __instance.localDecalPositions;
            int count = list != null ? list.Count : 0;
            if (count == 0)
            {
                __result = false;
                return false;
            }

            float ignoreR = __instance.DecalDescriptor.IgnoreRadius;
            float rSq = ignoreR * ignoreR;
            Matrix4x4 m = __instance.transform.localToWorldMatrix;
            float c0x = m.m00, c0y = m.m10, c0z = m.m20;
            float c1x = m.m01, c1y = m.m11, c1z = m.m21;
            float sxSq = c0x * c0x + c0y * c0y + c0z * c0z;
            float sySq = c1x * c1x + c1y * c1y + c1z * c1z;
            float dot = c0x * c1x + c0y * c1y + c0z * c1z;
            // Fall back to vanilla TransformPoint when matrix has shear (non-orthogonal local X/Y axes)
            if (Mathf.Abs(dot) > 1e-4f || (sxSq * sySq > 0f && (dot * dot) > 1e-8f * sxSq * sySq))
                return true;

            float lx = localPosition.x;
            float ly = localPosition.y;

            for (int i = 0; i < count; i++)
            {
                Vector2 p = list[i];
                float dx = lx - p.x;
                float dy = ly - p.y;
                if (dx * dx * sxSq + dy * dy * sySq < rSq)
                {
                    __result = true;
                    return false;
                }
            }

            __result = false;
            return false;
        }

        // 13. Throttle sleeping contraption wires (FixedJointWireBehaviour, DistanceJointWireBehaviour, SpringCableBehaviour) under load
        private static bool ShouldRunSleepingWireUpdate(WireBehaviour wire)
        {
            if (!BallastGovernor.ActiveAndLoaded || BallastGovernor.LivePressure <= 0.20f) return true;
            if (Global.main != null && Global.main.ShowLimbStatus) return true;
            if (wire.IsMouseInsideBounds) return true;

            PhysicalBehaviour pb = wire.physicalBehaviour;
            AnchoredJoint2D jt = wire.untypedJoint;
            if (pb == null || pb.rigidbody == null || jt == null || jt.connectedBody == null) return true;

            if (pb.rigidbody.IsSleeping() && jt.connectedBody.IsSleeping())
                return (((wire.GetInstanceID() + Time.frameCount) & 3) == 0);
            return true;
        }

        [HarmonyPatch(typeof(FixedJointWireBehaviour), "Update")]
        [HarmonyPrefix]
        private static bool OnFixedWireUpdate(FixedJointWireBehaviour __instance)
        {
            return ShouldRunSleepingWireUpdate(__instance);
        }

        [HarmonyPatch(typeof(DistanceJointWireBehaviour), "Update")]
        [HarmonyPrefix]
        private static bool OnDistanceWireUpdate(DistanceJointWireBehaviour __instance)
        {
            return ShouldRunSleepingWireUpdate(__instance);
        }

        [HarmonyPatch(typeof(SpringCableBehaviour), "Update")]
        [HarmonyPrefix]
        private static bool OnSpringCableUpdate(SpringCableBehaviour __instance)
        {
            return ShouldRunSleepingWireUpdate(__instance);
        }

        // 13b. Cache DistanceJointWireBehaviour.CalculateParabola when endpoints & distance haven't changed
        [HarmonyPatch(typeof(DistanceJointWireBehaviour), "CalculateParabola")]
        [HarmonyPrefix]
        private static bool OnCalculateParabola(DistanceJointWireBehaviour __instance, Vector3 pointA, Vector3 pointB, int vertexCount, ref Vector3[] vertices)
        {
            if (!BallastGovernor.ActiveAndLoaded || __instance.typedJoint == null || vertices == null || vertices.Length <= vertexCount)
                return true;

            float dist = __instance.typedJoint.distance;
            int id = __instance.GetInstanceID();
            WireEndpointCache prev;
            if (_wireParabolaCache.TryGetValue(id, out prev))
            {
                if (prev.VertexCount == vertexCount &&
                    Mathf.Abs(prev.Distance - dist) < 0.0005f &&
                    (prev.PointA - pointA).sqrMagnitude < 1e-6f &&
                    (prev.PointB - pointB).sqrMagnitude < 1e-6f)
                {
                    return false;
                }
            }
            else if (_wireParabolaCache.Count > 4096)
            {
                _wireParabolaCache.Clear();
            }

            prev.PointA = pointA;
            prev.PointB = pointB;
            prev.Distance = dist;
            prev.VertexCount = vertexCount;
            _wireParabolaCache[id] = prev;
            return true;
        }

        // 14. Fix vanilla BulbBehaviour.Break per-frame overheat spam & track dynamically added DebrisComponents
        [HarmonyPatch(typeof(BulbBehaviour), "Break", new Type[] { typeof(Vector2) })]
        [HarmonyPrefix]
        private static bool OnBulbBreakPrefix(BulbBehaviour __instance, out bool __state)
        {
            __state = __instance.Broken;
            if (BallastGovernor.ActiveAndLoaded && __instance.Broken)
                return false;
            return true;
        }

        [HarmonyPatch(typeof(BulbBehaviour), "Break", new Type[] { typeof(Vector2) })]
        [HarmonyPostfix]
        private static void OnBulbBreakPostfix(BulbBehaviour __instance, bool __state)
        {
            if (__state || BallastGovernor.Instance == null) return;
            DebrisComponent d1 = __instance.GetComponent<DebrisComponent>();
            if (d1 != null) BallastGovernor.Instance.RegisterDebris(d1);
            if (__instance.OtherPart != null)
            {
                DebrisComponent d2 = __instance.OtherPart.GetComponent<DebrisComponent>();
                if (d2 != null) BallastGovernor.Instance.RegisterDebris(d2);
            }
        }

        // 15. Hover.CheckMouseInput: skip 7/8 frames when mouse is stationary and cursor isn't near this hoverable wire/pin
        [HarmonyPatch(typeof(Hover), "CheckMouseInput")]
        [HarmonyPrefix]
        private static bool OnHoverCheckMouseInput(Hover __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded || Global.main == null) return true;
            if (__instance.IsMouseInsideBounds || __instance.IsMouseOverlapping) return true;

            int frame = Time.frameCount;
            if (_hoverMouseFrame != frame)
            {
                _hoverMouseFrame = frame;
                Vector3 mp = Global.main.MousePosition;
                _hoverMouseStationary = (mp - _hoverLastMousePos).sqrMagnitude < 1e-6f;
                _hoverLastMousePos = mp;
            }

            if (_hoverMouseStationary)
                return (((__instance.GetInstanceID() + frame) & 7) == 0);

            return true;
        }

        // 16. LocalFirePropagationMap dirty-set: skip FixedUpdate when unlit & cooled (handles both IgniteAt and Ignite())
        [HarmonyPatch(typeof(LocalFirePropagationMap), "IgniteAt")]
        [HarmonyPostfix]
        private static void OnFireMapIgniteAt(LocalFirePropagationMap __instance)
        {
            if (__instance != null)
                _activeFireMaps.Add(__instance.GetInstanceID());
        }

        [HarmonyPatch(typeof(LocalFirePropagationMap), "FixedUpdate")]
        [HarmonyPrefix]
        private static bool OnFireMapFixedUpdate(LocalFirePropagationMap __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded || _fireMapPhysRef == null) return true;

            PhysicalBehaviour pb = _fireMapPhysRef(__instance);
            int id = __instance.GetInstanceID();

            if (pb != null && pb.OnFire)
            {
                _activeFireMaps.Add(id);
                return true;
            }

            if (!_activeFireMaps.Contains(id))
                return false;

            if (((id + BallastGovernor.PhysicsFixedTick) & 15) == 0)
            {
                LocalFirePropagationMap.BurnPoint[] pts = __instance.Points;
                if (pts == null || pts.Length == 0)
                {
                    _activeFireMaps.Remove(id);
                    return false;
                }
                bool anyHot = false;
                for (int i = 0; i < pts.Length; i++)
                {
                    if (pts[i].FireIntensity > 0.001f)
                    {
                        anyHot = true;
                        break;
                    }
                }
                if (!anyHot)
                {
                    _activeFireMaps.Remove(id);
                    return false;
                }
            }

            return true;
        }

        // 17. EnergyWireBehaviour.SetWireColours dirty-check: skip rewriting WireColor at 50 Hz on uncharged wires
        [HarmonyPatch(typeof(EnergyWireBehaviour), "SetWireColours")]
        [HarmonyPrefix]
        private static bool OnEnergyWireSetColours(EnergyWireBehaviour __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded || __instance.physicalBehaviour == null) return true;
            int id = __instance.GetInstanceID();
            if (__instance.physicalBehaviour.GetChargeWithWireResistance() > 0.001f)
            {
                _cleanEnergyWires.Remove(id);
                return true;
            }
            if (_cleanEnergyWires.Contains(id))
                return false;

            if (_cleanEnergyWires.Count > 4096) _cleanEnergyWires.Clear();
            _cleanEnergyWires.Add(id);
            return true;
        }

        // 18. PinBehaviour.SyncChildPos dirty-check by lossyScale & LocalAnchor
        [HarmonyPatch(typeof(PinBehaviour), "SyncChildPos")]
        [HarmonyPrefix]
        private static bool OnPinSyncChildPos(PinBehaviour __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded) return true;
            Vector3 s = __instance.transform.lossyScale;
            Vector2 a = __instance.LocalAnchor;
            int id = __instance.GetInstanceID();

            PinScaleCache prev;
            if (_pinScaleCache.TryGetValue(id, out prev))
            {
                if (prev.LossyScale == s && prev.LocalAnchor == a)
                    return false;
            }
            else if (_pinScaleCache.Count > 4096)
            {
                _pinScaleCache.Clear();
            }

            prev.LossyScale = s;
            prev.LocalAnchor = a;
            _pinScaleCache[id] = prev;
            return true;
        }

        // 19. Dirty-check breakForce writes on SteelBindingBehaviour, SpringCableBehaviour, UseWireBehaviour, PinBehaviour (always includes breakForceBuffer for Slice!)
        private static bool IsBreakForceUnchanged(int id, float baseForce, float burnA, float burnB)
        {
            BreakForceCache prev;
            if (_breakForceCache.TryGetValue(id, out prev))
            {
                if (prev.BaseForce == baseForce &&
                    Mathf.Abs(prev.BurnA - burnA) < 0.001f &&
                    Mathf.Abs(prev.BurnB - burnB) < 0.001f)
                {
                    return true;
                }
            }
            else if (_breakForceCache.Count > 4096)
            {
                _breakForceCache.Clear();
            }

            prev.BaseForce = baseForce;
            prev.BurnA = burnA;
            prev.BurnB = burnB;
            _breakForceCache[id] = prev;
            return false;
        }

        [HarmonyPatch(typeof(SteelBindingBehaviour), "Tick")]
        [HarmonyPrefix]
        private static bool OnSteelBindingTick(SteelBindingBehaviour __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded || _steelBreakBufRef == null) return true;
            float buf = _steelBreakBufRef(__instance);
            if (buf <= 0f) return true; // Slice() sets breakForceBuffer = 0 -> let vanilla break joint immediately

            float burnA = __instance.physicalBehaviour != null ? __instance.physicalBehaviour.BurnProgress : 0f;
            float burnB = __instance.otherPhysicalBehaviour != null ? __instance.otherPhysicalBehaviour.BurnProgress : 0f;
            if (IsBreakForceUnchanged(__instance.GetInstanceID(), buf, burnA, burnB))
            {
                // Preserve rare (0.03%/tick) steel stress creak sound under load
                if (__instance.physicalBehaviour != null && UnityEngine.Random.value > 0.9997f)
                {
                    FixedJoint2D jt = __instance.typedJoint;
                    if (jt != null && jt.breakForce > 0f && !float.IsInfinity(jt.breakForce))
                    {
                        float thresh = 0.2f * jt.breakForce;
                        if (jt.reactionForce.sqrMagnitude > thresh * thresh && _steelStressField != null)
                        {
                            AudioClip[] clips = _steelStressField.GetValue(null) as AudioClip[];
                            if (clips != null && clips.Length > 0)
                                __instance.physicalBehaviour.PlayClipOnce(clips[UnityEngine.Random.Range(0, clips.Length)], 0.5f);
                        }
                    }
                }
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(UseWireBehaviour), "Tick")]
        [HarmonyPrefix]
        private static bool OnUseWireTick(UseWireBehaviour __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded || _useWireBreakBufRef == null) return true;
            if (!__instance.CanBreak) return false;
            float buf = _useWireBreakBufRef(__instance);
            if (buf <= 0f) return true;

            float burnA = __instance.physicalBehaviour != null ? __instance.physicalBehaviour.BurnProgress : 0f;
            float burnB = __instance.otherPhysicalBehaviour != null ? __instance.otherPhysicalBehaviour.BurnProgress : 0f;
            if (IsBreakForceUnchanged(__instance.GetInstanceID(), buf, burnA, burnB))
                return false;
            return true;
        }

        [HarmonyPatch(typeof(SpringCableBehaviour), "Tick")]
        [HarmonyPrefix]
        private static bool OnSpringCableTick(SpringCableBehaviour __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded || _springInitBreakRef == null) return true;
            float initF = _springInitBreakRef(__instance);
            if (float.IsInfinity(initF)) return false;

            float burnA = __instance.physicalBehaviour != null ? __instance.physicalBehaviour.BurnProgress : 0f;
            float burnB = __instance.otherPhysicalBehaviour != null ? __instance.otherPhysicalBehaviour.BurnProgress : 0f;
            if (IsBreakForceUnchanged(__instance.GetInstanceID(), initF, burnA, burnB))
                return false;
            return true;
        }

        [HarmonyPatch(typeof(PinBehaviour), "FixedUpdate")]
        [HarmonyPrefix]
        private static bool OnPinFixedUpdate(PinBehaviour __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded || _pinInitBreakRef == null) return true;
            float initF = _pinInitBreakRef(__instance);
            if (float.IsPositiveInfinity(initF)) return false;

            float burnA = __instance.PhysicalBehaviour != null ? __instance.PhysicalBehaviour.BurnProgress : 0f;
            float burnB = __instance.Other != null ? __instance.Other.BurnProgress : 0f;
            if (IsBreakForceUnchanged(__instance.GetInstanceID(), initF, burnA, burnB))
                return false;
            return true;
        }

        // 20. Throttle AmbientTemperatureGridBehaviour.TransferHeat on calm bodies under load (fixes -26% FPS hit when AmbientTemperatureTransfer=ON)
        //     Never throttle if the air grid cell overlapping the object differs significantly from the object's temperature.
        [HarmonyPatch(typeof(AmbientTemperatureGridBehaviour), "TransferHeat")]
        [HarmonyPrefix]
        private static bool OnAmbientTransferHeat(AmbientTemperatureGridBehaviour __instance, PhysicalBehaviour phys)
        {
            if (!BallastGovernor.ActiveAndLoaded || BallastGovernor.LivePressure <= 0.15f || phys == null) return true;
            if (phys.OnFire) return true;
            float physTemp = phys.Temperature;
            if (Mathf.Abs(physTemp - PhysicalBehaviour.AmbientTemperature) >= 1.5f)
                return true;

            if (__instance != null && __instance.World != null && __instance.World.Count > 0)
            {
                if (Mathf.Abs(__instance.GetTemperatureAtPoint(phys.transform.position) - physTemp) >= 1.5f)
                    return true;

                SpriteRenderer sr = phys.spriteRenderer;
                if (sr != null)
                {
                    Bounds b = sr.bounds;
                    Vector3 c = b.center;
                    if (Mathf.Abs(__instance.GetTemperatureAtPoint(c) - physTemp) >= 1.5f)
                        return true;

                    Vector3 ext = b.extents;
                    if (ext.x > 0.25f || ext.y > 0.25f)
                    {
                        float ex = Mathf.Min(ext.x, 15f);
                        float ey = Mathf.Min(ext.y, 15f);
                        if (Mathf.Abs(__instance.GetTemperatureAtPoint(new Vector2(c.x - ex, c.y - ey)) - physTemp) >= 1.5f ||
                            Mathf.Abs(__instance.GetTemperatureAtPoint(new Vector2(c.x + ex, c.y + ey)) - physTemp) >= 1.5f ||
                            Mathf.Abs(__instance.GetTemperatureAtPoint(new Vector2(c.x - ex, c.y + ey)) - physTemp) >= 1.5f ||
                            Mathf.Abs(__instance.GetTemperatureAtPoint(new Vector2(c.x + ex, c.y - ey)) - physTemp) >= 1.5f)
                        {
                            return true;
                        }

                        // Sample interior points along elongated beams so hot/cold cells off-center are not throttled
                        if (ex > 1.5f)
                        {
                            float step = Mathf.Max(1.0f, (ex * 2f) / 8f);
                            for (float ox = -ex + step; ox < ex - 0.1f; ox += step)
                            {
                                if (Mathf.Abs(__instance.GetTemperatureAtPoint(new Vector2(c.x + ox, c.y)) - physTemp) >= 1.5f)
                                    return true;
                            }
                        }
                        if (ey > 1.5f)
                        {
                            float step = Mathf.Max(1.0f, (ey * 2f) / 8f);
                            for (float oy = -ey + step; oy < ey - 0.1f; oy += step)
                            {
                                if (Mathf.Abs(__instance.GetTemperatureAtPoint(new Vector2(c.x, c.y + oy)) - physTemp) >= 1.5f)
                                    return true;
                            }
                        }
                    }
                }
            }

            bool sleeping = phys.rigidbody != null && phys.rigidbody.IsSleeping();
            int mask = sleeping ? 15 : 7;
            return (((phys.GetInstanceID() ^ BallastGovernor.PhysicsFixedTick) & mask) == 0);
        }

        // 21. Safe no-op for GForceMeasureBehaviour.FixedUpdate ONLY on frozen/sleeping bodies at zero velocity & zero sustainedAccel
        [HarmonyPatch(typeof(GForceMeasureBehaviour), "FixedUpdate")]
        [HarmonyPrefix]
        private static bool OnGForceFixedUpdate(GForceMeasureBehaviour __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded || _gforceRbRef == null || _gforceVelRef == null || _gforceSustRef == null)
                return true;

            Rigidbody2D rb = _gforceRbRef(__instance);
            if (rb == null) return true;
            if (rb.bodyType == RigidbodyType2D.Kinematic || rb.IsSleeping())
            {
                Vector2 v = _gforceVelRef(__instance);
                Vector2 sa = _gforceSustRef(__instance);
                if (v.x * v.x + v.y * v.y < 1e-6f && sa.x * sa.x + sa.y * sa.y < 1e-6f)
                    return false;
            }
            return true;
        }

        // 22. Exact no-op for PhysicalBehaviour.set_ShowOutline (eliminates hover micro-stutter on 1000+ part contraptions)
        [HarmonyPatch(typeof(PhysicalBehaviour), "ShowOutline", MethodType.Setter)]
        [HarmonyPrefix]
        private static bool OnSetShowOutline(PhysicalBehaviour __instance, bool value)
        {
            if (!BallastGovernor.ActiveAndLoaded || _physShowOutlineRef == null) return true;
            bool effective = value;
            if (UserPreferenceManager.Current == null || !UserPreferenceManager.Current.ShowOutlines || !__instance.HasOutline)
                effective = false;
            if (_physShowOutlineRef(__instance) == effective)
            {
                GameObject outlineGo = __instance.selectionOutlineObject;
                if (outlineGo == null || outlineGo.activeSelf == effective)
                    return false;
            }
            return true;
        }
    }
}
