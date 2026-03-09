#if MELONLOADER_IL2CPP
using ScheduleOneGame = Il2CppScheduleOne;
using Il2CppScheduleOne.PlayerScripts;
#else
using ScheduleOneGame = ScheduleOne;
using ScheduleOne.PlayerScripts;
#endif
using System.Reflection;
using HarmonyLib;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(Bhop.Bhop), Bhop.BuildInfo.Name, Bhop.BuildInfo.Version, Bhop.BuildInfo.Author, Bhop.BuildInfo.DownloadLink)]
[assembly: MelonColor()]
[assembly: MelonGame("TVGS", "Schedule I")]

namespace Bhop
{
    public static class BuildInfo
    {
        public const string Name = "Bhop";
        public const string Description = "Lets you Bhop like in Counter Strike.";
        public const string Author = "Jumble";
        public const string Company = null;
        public const string Version = "1.0";
        public const string DownloadLink = null;
    }

    public static class Config
    {
        private static MelonPreferences_Category configCategory;
        private static MelonPreferences_Entry<bool> enabledEntry;
        private static MelonPreferences_Entry<bool> autoBunnyhopEntry;

        private static MelonPreferences_Entry<float> forwardSpeedEntry;
        private static MelonPreferences_Entry<float> sideSpeedEntry;
        private static MelonPreferences_Entry<float> maxSpeedEntry;

        private static MelonPreferences_Entry<float> frictionEntry;
        private static MelonPreferences_Entry<float> stopSpeedEntry;
        private static MelonPreferences_Entry<float> accelerateEntry;
        private static MelonPreferences_Entry<float> airAccelerateEntry;

        private static MelonPreferences_Entry<float> jumpHeightEntry;

        public static bool Enabled => enabledEntry?.Value ?? true;
        public static bool AutoBunnyhop => autoBunnyhopEntry?.Value ?? true;

        public static float ForwardSpeed => forwardSpeedEntry?.Value ?? 20f;
        public static float SideSpeed => sideSpeedEntry?.Value ?? 2f;
        public static float MaxSpeed => maxSpeedEntry?.Value ?? 2f;

        public static float Friction => frictionEntry?.Value ?? 20f;
        public static float StopSpeed => stopSpeedEntry?.Value ?? 0.01524f;
        public static float Accelerate => accelerateEntry?.Value ?? 20f;
        public static float AirAccelerate => airAccelerateEntry?.Value ?? 1f;

        public static float JumpHeight => jumpHeightEntry?.Value ?? 2.1f;

        public static void Load()
        {
            configCategory = MelonPreferences.CreateCategory(BuildInfo.Name);

            enabledEntry = configCategory.CreateEntry("enabled", true);

            autoBunnyhopEntry = configCategory.CreateEntry("autoBunnyhop", true);

            forwardSpeedEntry = configCategory.CreateEntry("forwardSpeed", 20f);
            sideSpeedEntry = configCategory.CreateEntry("sideSpeed", 2f);
            maxSpeedEntry = configCategory.CreateEntry("maxSpeed", 2f);

            frictionEntry = configCategory.CreateEntry("friction", 20f);
            stopSpeedEntry = configCategory.CreateEntry("stopSpeed", 0.01524f);
            accelerateEntry = configCategory.CreateEntry("accelerate", 20f);
            airAccelerateEntry = configCategory.CreateEntry("airAccelerate", 1f);

            jumpHeightEntry = configCategory.CreateEntry("jumpHeight", 2.1f);
        }
    }

    public class Bhop : MelonMod
    {
        public override void OnInitializeMelon()
        {
            Config.Load();

            try
            {
                HarmonyInstance.PatchAll();
            }
            catch
            {
            }
        }

        #if MELONLOADER_IL2CPP
        [HarmonyPatch(typeof(PlayerMovement), nameof(PlayerMovement.Move))]
        #else
        [HarmonyPatch(typeof(PlayerMovement), "Move")]
        #endif
        private static class PlayerMovement_Move_Patch
        {
            private static readonly MethodInfo TryToggleCrouchMethod = AccessTools.Method(typeof(PlayerMovement), "TryToggleCrouch");

#if !MELONLOADER_IL2CPP
            private static readonly FieldInfo IsJumpingField = AccessTools.Field(typeof(PlayerMovement), "isJumping");
            private static readonly PropertyInfo IsSprintingProperty = AccessTools.Property(typeof(PlayerMovement), "isSprinting");
#endif

            private static Vector3 _velocity;
            private static bool _wasGrounded;
            private static int _groundedFrames;
            private static bool _initialized;
            private static int _lastFrameSeen = -1;
            private static bool _ranInFixedThisFrame;

            private const float SprintMultiplier = 1.25f;
            private const float CrouchMoveMultiplier = 0.33333333f;

            private const float GroundCheckDistance = 0.08f;
            private const float StickToGroundSpeed = 2.0f;

            private const float DistEpsilon = 0.03125f;
            private const float MinMoveFraction = 0.0001f;
            private const float EffectivelyHorizontalNormalY = 0.0001f;
            private const int MaxClipPlanes = 5;
            private const int MaxBumps = 4;
            private const float StandableNormalY = 0.7f;

            private static int GetMovementMask()
            {
                try
                {
                    int trashLayer = LayerMask.NameToLayer("Trash");
                    if (trashLayer >= 0)
                        return ~(1 << trashLayer);
                }
                catch
                {
                }

                return Physics.DefaultRaycastLayers;
            }

            private static void GetControllerCapsule(CharacterController controller, out Vector3 p1, out Vector3 p2, out float radius)
            {
                Transform t = controller.transform;
                Vector3 up = t.up;

                radius = Mathf.Max(0.0001f, controller.radius);
                float half = Mathf.Max(0f, controller.height * 0.5f - radius);
                Vector3 centerWorld = t.position + t.rotation * controller.center;

                p1 = centerWorld + up * half;
                p2 = centerWorld - up * half;
            }

            private static void GetControllerCapsuleAt(CharacterController controller, Vector3 worldPos, out Vector3 p1, out Vector3 p2, out float radius)
            {
                Transform t = controller.transform;
                Vector3 up = t.up;

                radius = Mathf.Max(0.0001f, controller.radius);
                float half = Mathf.Max(0f, controller.height * 0.5f - radius);
                Vector3 centerWorld = worldPos + t.rotation * controller.center;

                p1 = centerWorld + up * half;
                p2 = centerWorld - up * half;
            }

            private static int ClipVelocity(Vector3 inVelocity, Vector3 planeNormal, out Vector3 outVelocity)
            {
                int blocked = 0;

                float angle = planeNormal.y;
                if (angle > 0f)
                    blocked |= 0x1;
                if (Mathf.Abs(angle) <= EffectivelyHorizontalNormalY)
                    blocked |= 0x2;

                float backoff = Vector3.Dot(inVelocity, planeNormal);
                outVelocity = inVelocity - planeNormal * backoff;

                float adjust = Vector3.Dot(outVelocity, planeNormal);
                if (adjust < 0f)
                {
                    adjust = Mathf.Min(adjust, -DistEpsilon);
                    outVelocity -= planeNormal * adjust;
                }

                return blocked;
            }

            private static int TryPlayerMove(CharacterController controller, ref Vector3 velocity, float dt)
            {
                float timeLeft = dt;
                int blocked = 0;
                int numPlanes = 0;
                var planes = new Vector3[MaxClipPlanes];

                Vector3 originalVelocity = velocity;
                Vector3 primalVelocity = velocity;

                int mask = GetMovementMask();
                float skin = Mathf.Max(0.001f, controller.skinWidth);
                float longSide = Mathf.Sqrt(skin * skin + skin * skin);

                Vector3 simulatedPos = controller.transform.position;

                for (int bump = 0; bump < MaxBumps; bump++)
                {
                    if (velocity.sqrMagnitude <= 0f)
                        break;

                    Vector3 delta = velocity * timeLeft;
                    float dist = delta.magnitude;
                    if (dist <= 0.00001f)
                        break;

                    Vector3 dir = delta / dist;

                    GetControllerCapsuleAt(controller, simulatedPos, out Vector3 p1, out Vector3 p2, out float radius);

                    float castDist = dist + longSide;
                    bool hitSomething = Physics.CapsuleCast(p1, p2, radius, dir, out RaycastHit hit, castDist, mask, QueryTriggerInteraction.Ignore);

                    float moveDist = hitSomething ? Mathf.Max(0f, hit.distance - longSide) : dist;
                    float fraction = dist > 0.00001f ? (moveDist / dist) : 1f;

                    if (fraction > 0f && fraction < MinMoveFraction)
                        fraction = 0f;

                    if (fraction > 0f)
                    {
                        simulatedPos += dir * moveDist;
                        originalVelocity = velocity;
                        numPlanes = 0;
                    }

                    if (!hitSomething)
                        break;

                    if (fraction >= 1f)
                        break;

                    Vector3 normal = hit.normal;

                    try
                    {
                        if (hit.collider != null)
                        {
                            Ray normalRay = new Ray(hit.point - dir * 0.001f, dir);
                            if (hit.collider.Raycast(normalRay, out RaycastHit normalHit, 0.01f))
                                normal = normalHit.normal;
                        }
                    }
                    catch
                    {
                    }

                    if (normal.y > StandableNormalY)
                        blocked |= 0x1;

                    if (Mathf.Abs(normal.y) < EffectivelyHorizontalNormalY)
                    {
                        normal.y = 0f;
                        blocked |= 0x2;
                    }

                    timeLeft -= timeLeft * fraction;

                    if (numPlanes >= MaxClipPlanes)
                    {
                        velocity = Vector3.zero;
                        break;
                    }

                    planes[numPlanes++] = normal;

                    Vector3 newVelocity = velocity;

                    if (numPlanes == 1)
                    {
                        ClipVelocity(originalVelocity, planes[0], out newVelocity);
                        velocity = newVelocity;
                        originalVelocity = newVelocity;
                        continue;
                    }

                    int i;
                    for (i = 0; i < numPlanes; i++)
                    {
                        ClipVelocity(originalVelocity, planes[i], out newVelocity);

                        int j;
                        for (j = 0; j < numPlanes; j++)
                        {
                            if (j == i)
                                continue;

                            if (Vector3.Dot(newVelocity, planes[j]) < 0f)
                                break;
                        }

                        if (j == numPlanes)
                            break;
                    }

                    if (i != numPlanes)
                    {
                        velocity = newVelocity;
                    }
                    else
                    {
                        if (numPlanes != 2)
                        {
                            velocity = Vector3.zero;
                            break;
                        }

                        Vector3 creaseDir = Vector3.Cross(planes[0], planes[1]);
                        float len = creaseDir.magnitude;
                        if (len > 0.0001f)
                            creaseDir /= len;

                        float dirDot = Vector3.Dot(creaseDir, velocity);
                        velocity = creaseDir * dirDot;
                    }

                    if (Vector3.Dot(velocity, primalVelocity) <= 0f)
                    {
                        velocity = Vector3.zero;
                        break;
                    }
                }

                return blocked;
            }

            private static bool CheckGrounded(CharacterController controller)
            {
                try
                {
                    GetControllerCapsule(controller, out Vector3 p1, out Vector3 p2, out float radius);

                    int mask = GetMovementMask();
                    float skin = Mathf.Max(0.001f, controller.skinWidth);
                    float longSide = Mathf.Sqrt(skin * skin + skin * skin);

                    float r = Mathf.Max(0.0001f, radius * 0.95f);
                    Vector3 down = -controller.transform.up;

                    return Physics.CapsuleCast(p1, p2, r, down, out _, GroundCheckDistance + longSide, mask, QueryTriggerInteraction.Ignore);
                }
                catch
                {
                    return false;
                }
            }

            private static void ApplyFriction(PlayerMovement pm, float dt)
            {
                float speed = new Vector3(_velocity.x, 0f, _velocity.z).magnitude;
                if (speed < 0.0001905f)
                    return;

                float slippery;
                try
                {
                    slippery = PlayerMovement.SlipperyMovementMultiplier;
                }
                catch
                {
                    slippery = 1f;
                }

                float friction = Config.Friction / Mathf.Max(0.0001f, slippery);
                float control = speed < Config.StopSpeed ? Config.StopSpeed : speed;
                float drop = control * friction * dt;

                float newspeed = speed - drop;
                if (newspeed < 0f)
                    newspeed = 0f;

                if (newspeed != speed)
                {
                    float scale = newspeed / speed;
                    _velocity.x *= scale;
                    _velocity.z *= scale;
                }
            }

            private static void Accelerate(Vector3 wishDir, float wishSpeed, float accel, float dt)
            {
                float currentSpeed = Vector3.Dot(_velocity, wishDir);
                float addSpeed = wishSpeed - currentSpeed;
                if (addSpeed <= 0f)
                    return;

                float accelSpeed = accel * dt * wishSpeed;
                if (accelSpeed > addSpeed)
                    accelSpeed = addSpeed;

                _velocity += wishDir * accelSpeed;
            }

            private static void AirAccelerate(Vector3 wishDir, float wishSpeed, float accel, float dt)
            {
                float wishSpdClamped = Mathf.Min(wishSpeed, 1f);
                float currentSpeed = Vector3.Dot(_velocity, wishDir);
                float addSpeed = wishSpdClamped - currentSpeed;
                if (addSpeed <= 0f)
                    return;

                float accelSpeed = accel * dt * wishSpeed;
                if (accelSpeed > addSpeed)
                    accelSpeed = addSpeed;

                _velocity += wishDir * accelSpeed;
            }

            [HarmonyPrefix]
            private static bool Prefix(PlayerMovement __instance)
            {
                if (!Config.Enabled)
                    return true;

                int frame = Time.frameCount;
                if (frame != _lastFrameSeen)
                {
                    _lastFrameSeen = frame;
                    _ranInFixedThisFrame = false;
                }

                if (__instance == null)
                    return true;

                CharacterController controller;
                try
                {
                    controller = __instance.Controller;
                }
                catch
                {
                    return true;
                }

                if (controller == null || !controller.enabled)
                    return true;

                try
                {
                    if (__instance.CurrentVehicle != null)
                        return true;
                }
                catch
                {
                }

                float dt;
                if (Time.inFixedTimeStep)
                {
                    _ranInFixedThisFrame = true;
                    dt = Time.fixedDeltaTime;
                }
                else
                {
                    if (_ranInFixedThisFrame)
                        return false;

                    dt = Time.deltaTime;
                    if (dt <= 0f)
                        dt = Time.fixedDeltaTime;
                }

                if (!_initialized)
                {
                    _initialized = true;
                    try
                    {
                        _velocity = controller.velocity;
                    }
                    catch
                    {
                        _velocity = Vector3.zero;
                    }
                }

                bool grounded = CheckGrounded(controller);
                if (grounded)
                    _groundedFrames++;
                else
                    _groundedFrames = 0;

                if (grounded)
                {
                    if (_velocity.y < 0f)
                        _velocity.y = -StickToGroundSpeed;
                }
                else
                {
                    _velocity.y += Physics.gravity.y * dt * PlayerMovement.GravityMultiplier;
                }

                bool canMove = true;
                bool canJump = true;
                try { canMove = __instance.CanMove; } catch { }
                try { canJump = __instance.CanJump; } catch { }

                bool isTyping = false;
                try { isTyping = ScheduleOneGame.GameInput.IsTyping; } catch { }

                try
                {
                    if (canMove && !isTyping && ScheduleOneGame.GameInput.GetButtonDown(ScheduleOneGame.GameInput.ButtonCode.Crouch))
                        TryToggleCrouchMethod?.Invoke(__instance, System.Array.Empty<object>());
                }
                catch
                {
                }

                bool isCrouched = false;
                try { isCrouched = __instance.IsCrouched; } catch { }

                float fmove = 0f;
                float smove = 0f;
                try
                {
                    if (ScheduleOneGame.GameInput.GetButton(ScheduleOneGame.GameInput.ButtonCode.Forward))
                        fmove += Config.ForwardSpeed;
                    if (ScheduleOneGame.GameInput.GetButton(ScheduleOneGame.GameInput.ButtonCode.Backward))
                        fmove -= Config.ForwardSpeed;
                    if (ScheduleOneGame.GameInput.GetButton(ScheduleOneGame.GameInput.ButtonCode.Left))
                        smove -= Config.SideSpeed;
                    if (ScheduleOneGame.GameInput.GetButton(ScheduleOneGame.GameInput.ButtonCode.Right))
                        smove += Config.SideSpeed;
                }
                catch
                {
                }

                if (isCrouched)
                {
                    fmove *= CrouchMoveMultiplier;
                    smove *= CrouchMoveMultiplier;
                }

                bool sprintHeld = false;
                try { sprintHeld = ScheduleOneGame.GameInput.GetButton(ScheduleOneGame.GameInput.ButtonCode.Sprint); } catch { }
                bool wantsSprint = sprintHeld && canMove && !isCrouched && (Mathf.Abs(fmove) > 0.0001f || Mathf.Abs(smove) > 0.0001f);

#if MELONLOADER_IL2CPP
                try { __instance.IsSprinting = wantsSprint; } catch { }
#else
                try { IsSprintingProperty?.SetValue(__instance, wantsSprint); } catch { }
#endif

                Vector3 forward;
                Vector3 right;
                try
                {
                    Transform t = __instance.Player.transform;
                    forward = t.forward;
                    right = t.right;
                }
                catch
                {
                    forward = Vector3.forward;
                    right = Vector3.right;
                }

                forward.y = 0f;
                right.y = 0f;
                forward.Normalize();
                right.Normalize();

                Vector3 wishVel = forward * fmove + right * smove;
                float wishSpeed = wishVel.magnitude;
                Vector3 wishDir = wishSpeed > 0.0001f ? (wishVel / wishSpeed) : Vector3.zero;

                float maxSpeed = wantsSprint ? (Config.MaxSpeed * SprintMultiplier) : Config.MaxSpeed;
                if (wishSpeed > maxSpeed)
                    wishSpeed = maxSpeed;

                bool wantJump = false;
                try
                {
                    wantJump = Config.AutoBunnyhop
                        ? ScheduleOneGame.GameInput.GetButton(ScheduleOneGame.GameInput.ButtonCode.Jump)
                        : ScheduleOneGame.GameInput.GetButtonDown(ScheduleOneGame.GameInput.ButtonCode.Jump);
                }
                catch
                {
                }

                try
                {
                    if (wantJump && grounded && canMove && canJump && !isTyping && !__instance.IsJumping)
                    {
#if MELONLOADER_IL2CPP
                        __instance.IsJumping = true;
#else
                        try { IsJumpingField?.SetValue(__instance, true); } catch { }
#endif

                        try { __instance.onJump?.Invoke(); } catch { }
                        try { Player.Local?.PlayJumpAnimation(); } catch { }

                        float jumpForce = PlayerMovement.JumpForce;
                        float jumpMul = PlayerMovement.JumpMultiplier;
                        _velocity.y = Mathf.Sqrt(Mathf.Max(0f, 2f * jumpForce * jumpMul * Config.JumpHeight));
                        grounded = false;
                    }
                }
                catch
                {
                }

                if (grounded)
                {
                    if (_groundedFrames > 1 || _wasGrounded)
                        ApplyFriction(__instance, dt);

                    if (canMove)
                        Accelerate(wishDir, wishSpeed, Config.Accelerate, dt);
                }
                else
                {
                    if (canMove)
                        AirAccelerate(wishDir, wishSpeed, Config.AirAccelerate, dt);
                }

                TryPlayerMove(controller, ref _velocity, dt);
                controller.Move(_velocity * dt);

                bool groundedAfter = CheckGrounded(controller);
                _wasGrounded = groundedAfter;
                if (groundedAfter)
                {
                    try
                    {
                        if (__instance.IsJumping)
                        {
#if MELONLOADER_IL2CPP
                            __instance.IsJumping = false;
#else
                            try { IsJumpingField?.SetValue(__instance, false); } catch { }
#endif
                        }
                    }
                    catch
                    {
                    }

                    if (_velocity.y < 0f)
                        _velocity.y = -StickToGroundSpeed;
                }

                return false;
            }
        }
    }
}
