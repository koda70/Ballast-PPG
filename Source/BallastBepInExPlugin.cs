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
    [BepInPlugin("koda70.ballast.ppg", "Ballast", "2.5.0")]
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
            Logger.LogInfo("Ballast 2.5 by koda70 loaded.");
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
                    Logger.LogInfo("BallastGovernor 2.5 attached to Main scene.");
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

        [HarmonyPatch(typeof(ExplosionCreator), "CreatePulseExplosion", new Type[] { typeof(Vector3), typeof(float), typeof(float), typeof(bool), typeof(bool) })]
        [HarmonyPrefix]
        private static void OnPulseExplode(Vector3 position, float force, float range)
        {
            if (BallastGovernor.Instance == null) return;
            float r = Mathf.Clamp(Mathf.Max(range * 2.5f, 12f + force), 12f, 60f);
            BallastGovernor.Instance.WakeBodiesInRadius(position, r);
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

        private static readonly Dictionary<int, SkinStateCache> _skinCache = new Dictionary<int, SkinStateCache>(1024);
        private static int _slideAudioFrame = -1;
        private static int _slideAudioActiveCount = 0;
        private static Func<FancyBloodSplatController, int> _getFancyBloodCount;

        public static void InitAccessors()
        {
            if (_getFancyBloodCount != null) return;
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
            catch
            {
                _getFancyBloodCount = null;
            }
        }

        public static void ClearCaches()
        {
            _skinCache.Clear();
            _slideAudioFrame = -1;
            _slideAudioActiveCount = 0;
        }

        private static bool IsCalmTemperature(PhysicalBehaviour pb)
        {
            if (!pb.SimulateTemperature) return true;
            float t = pb.Temperature;
            if (Mathf.Abs(t - PhysicalBehaviour.AmbientTemperature) < 2.0f) return true;
            // Living human limbs sit around ~37C; only extreme hot/cold objects need 50 Hz thermal transfer
            if (t >= 30f && t <= 42f) return true;
            return false;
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

        // 1b. Skip PhysicalBehaviour.ManagedUpdate on deeply-frozen calm dead limbs
        [HarmonyPatch(typeof(PhysicalBehaviour), "ManagedUpdate")]
        [HarmonyPrefix]
        private static bool OnPhysicalManagedUpdate(PhysicalBehaviour __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded) return true;
            if (!BallastGovernor.IsPhysFrozen(__instance.GetInstanceID())) return true;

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

        // 1c. Skip PhysicalBehaviour.ManagedLateUpdate on deeply-frozen Kinematic limbs (velocity is always zero)
        [HarmonyPatch(typeof(PhysicalBehaviour), "ManagedLateUpdate")]
        [HarmonyPrefix]
        private static bool OnPhysicalManagedLateUpdate(PhysicalBehaviour __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded) return true;
            return !BallastGovernor.IsPhysFrozen(__instance.GetInstanceID());
        }

        // 2. Throttle redundant OnCollisionStayWithoutSleep (GetContacts) on calm ambient AND normal-body-temp living bodies
        //    Preserves 100% of bladed slashing (SlashColliders), fast scraping sparks, burning, charged, and hot/frozen objects.
        [HarmonyPatch(typeof(PhysicalBehaviour), "OnCollisionStayWithoutSleep")]
        [HarmonyPrefix]
        private static bool OnCollisionStayWithoutSleepPrefix(PhysicalBehaviour __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded) return true;
            float p = BallastGovernor.LivePressure;
            if (p <= 0.12f) return true;

            if (__instance.OnFire || __instance.Charge > 0.01f) return true;
            if (__instance.SlashColliders != null && __instance.SlashColliders.Length > 0) return true;
            if (!IsCalmTemperature(__instance)) return true;

            Rigidbody2D rb = __instance.rigidbody;
            if (rb != null)
            {
                Vector2 v = rb.velocity;
                if (v.x * v.x + v.y * v.y > 4.0f) return true;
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

        // 5. Dirty-check SkinMaterialHandler.OnWillRenderObject (now includes Temperature for cryo/heat/thermal accuracy)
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

        // 9. Throttle idle BleedingParticleBehaviour.Update when not bleeding and particle system is stopped
        [HarmonyPatch(typeof(BleedingParticleBehaviour), "Update")]
        [HarmonyPrefix]
        private static bool OnBleedingParticleUpdate(BleedingParticleBehaviour __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded || BallastGovernor.LivePressure <= 0.15f) return true;

            CirculationBehaviour cb = __instance.CirculationBehaviour;
            if (cb != null && cb.BleedingPointCount == 0 && cb.BleedingRate <= 0.001f && cb.InternalBleedingIntensity <= 0.001f)
            {
                if (__instance.BloodParticleSystem == null || !__instance.BloodParticleSystem.isPlaying)
                {
                    int hash = (__instance.GetInstanceID() + Time.frameCount) & 0x7FFFFFFF;
                    return (hash % 10) == 0;
                }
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

            // Offscreen calm limbs: run at 25 Hz (skip every 2nd tick)
            if (pb.spriteRenderer != null && !pb.spriteRenderer.isVisible)
                return (((id + tick) & 1) == 0);

            // On-screen calm limbs under heavy overload: skip 1 out of every 3 ticks (33 Hz, preserves upright balance)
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

        // 12. Exact mathematical no-op short-circuit for idle FancyBloodSplatController.FixedUpdate
        [HarmonyPatch(typeof(FancyBloodSplatController), "FixedUpdate")]
        [HarmonyPrefix]
        private static bool OnFancyBloodFixedUpdate(FancyBloodSplatController __instance)
        {
            if (!BallastGovernor.ActiveAndLoaded) return true;
            if (_getFancyBloodCount == null) return true;
            if (!__instance.Continuous && !__instance.DestroyWhenNoParticles && _getFancyBloodCount(__instance) == 0)
                return false;
            return true;
        }

        // 13. Throttle sleeping contraption wires (FixedJointWireBehaviour & DistanceJointWireBehaviour) under load
        private static bool ShouldRunSleepingWireUpdate(WireBehaviour wire)
        {
            if (!BallastGovernor.ActiveAndLoaded || BallastGovernor.LivePressure <= 0.20f) return true;
            if (Global.main != null && Global.main.ShowLimbStatus) return true;
            if (wire.IsMouseInsideBounds) return true;

            PhysicalBehaviour pb = wire.physicalBehaviour;
            AnchoredJoint2D jt = wire.untypedJoint;
            if (pb == null || pb.rigidbody == null || jt == null || jt.connectedBody == null) return true;

            if (pb.rigidbody.IsSleeping() && jt.connectedBody.IsSleeping())
            {
                return (((wire.GetInstanceID() + Time.frameCount) & 3) == 0);
            }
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
    }
}
