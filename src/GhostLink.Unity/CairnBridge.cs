using System;
using GhostLink;
using UnityEngine;
using UnityEngine.SceneManagement;

#if GHOSTLINK_IL2CPP
using TheGameBakers.Cairn.Save.Latest;
#endif

namespace GhostLink.Client
{
    /// <summary>
    /// 孤山独影（Cairn）原生游戏桥接层：
    /// 1) 场景共享：通过 CairnSceneManager 解析 World / Zone / Standalone，使同一大世界（如 Kami 山）
    ///    跨区域流式加载的所有子场景共享同一个 SceneId，避免切区时队友消失或插值跳变；
    /// 2) 人物映射：通过 PawnManager + PawnControllerSwitcher + Animator 直接绑定 Aava/Marco，
    ///    在行走、攀爬、悬垂、坠落、休整等所有模式下稳定提取 15 个关键关节点与状态位；
    /// 3) 纯离线可用：完全不依赖 Steam / 在线幽灵服务，适用于学习版局域网联机。
    /// </summary>
    internal static class CairnBridge
    {
        public struct SampleResult
        {
            public bool Valid;
            public Transform RootTransform;
            public Vector3 Position;
            public Quaternion Rotation;
            public Vector3 Velocity;
            public bool HasVelocity;
            public PlayerFlags Flags;
            public SkeletonPose Skeleton;
            public string Description;
            public string ModeLabel;
        }

#if GHOSTLINK_IL2CPP
        private static readonly HumanBodyBones[] TrackedBones = new HumanBodyBones[]
        {
            HumanBodyBones.Hips,
            HumanBodyBones.Chest,
            HumanBodyBones.Head,
            HumanBodyBones.LeftUpperArm,
            HumanBodyBones.LeftLowerArm,
            HumanBodyBones.LeftHand,
            HumanBodyBones.RightUpperArm,
            HumanBodyBones.RightLowerArm,
            HumanBodyBones.RightHand,
            HumanBodyBones.LeftUpperLeg,
            HumanBodyBones.LeftLowerLeg,
            HumanBodyBones.LeftFoot,
            HumanBodyBones.RightUpperLeg,
            HumanBodyBones.RightLowerLeg,
            HumanBodyBones.RightFoot
        };

        private static string _lastCanonicalKey = "";
        private static string _lastDisplayName = "等待进入游戏";
        private static Animator _cachedAnimator;
        private static GameObject _cachedMcObject;
        private static Transform[] _cachedBones;

        public static bool IsInMainMenu()
        {
            try
            {
                GlobalGameManager ggm = GlobalGameManager.Instance;
                if (ggm != null && ggm.IsInMenu)
                {
                    return true;
                }
            }
            catch (Exception)
            {
            }

            try
            {
                CairnSceneManager csm = CairnSceneManager.Instance;
                if (csm != null && csm.isLoadingMainMenu)
                {
                    return true;
                }
            }
            catch (Exception)
            {
            }

            return false;
        }

        /// <summary>
        /// 解析当前规范场景键（canonicalKey）：
        /// - 处于开放世界（World，如 Mount Kami / Practice World）时，统一以 "world:<worldName>" 为键，
        ///   这样无论玩家在哪个流式子区域（Zone / Subscene），都共享同一坐标系并互相可见；
        /// - 处于独立场景（Standalone，如室内/教学/过场房间）时，以 "scene:<standaloneKey>" 为键；
        /// - 流式加载过渡帧保持上一个有效键，避免切区瞬间幽灵闪烁或清空快照。
        /// </summary>
        public static bool TryGetSceneIdentity(out string canonicalKey, out string displayName, out bool isLoading)
        {
            canonicalKey = _lastCanonicalKey;
            displayName = _lastDisplayName;
            isLoading = false;

            if (IsInMainMenu())
            {
                _lastCanonicalKey = "";
                _lastDisplayName = "主菜单";
                canonicalKey = "";
                displayName = _lastDisplayName;
                return false;
            }

            try
            {
                CairnSceneManager csm = CairnSceneManager.Instance;
                if (csm != null)
                {
                    isLoading = csm.IsLoadingOrUnloadingScenes || csm.IsTraveling;

                    string world = null;
                    string zone = null;
                    string standalone = null;

                    try
                    {
                        var level = csm.GetCurrentLoadedLevel();
                        world = level.Item1;
                        zone = level.Item2;
                        standalone = level.Item3;
                    }
                    catch (Exception)
                    {
                    }

                    if (string.IsNullOrEmpty(standalone))
                    {
                        try { standalone = csm.currentStandalonePrimaryKey; }
                        catch (Exception) { }
                    }

                    if (!string.IsNullOrEmpty(world))
                    {
                        canonicalKey = "world:" + world.Trim().ToLowerInvariant();
                        displayName = string.IsNullOrEmpty(zone)
                            ? ("世界: " + world)
                            : ("世界: " + world + " (" + zone + ")");
                        _lastCanonicalKey = canonicalKey;
                        _lastDisplayName = displayName;
                        return true;
                    }

                    if (!string.IsNullOrEmpty(standalone))
                    {
                        canonicalKey = "scene:" + standalone.Trim().ToLowerInvariant();
                        displayName = "场景: " + standalone;
                        _lastCanonicalKey = canonicalKey;
                        _lastDisplayName = displayName;
                        return true;
                    }

                    try
                    {
                        var loc = csm.GetCurrentLocation();
                        if (loc != null)
                        {
                            string locId = loc.GetIdentifier();
                            if (!string.IsNullOrEmpty(locId))
                            {
                                string kind = loc.GetKind().ToString();
                                canonicalKey = kind.ToLowerInvariant() + ":" + locId.Trim().ToLowerInvariant();
                                displayName = kind + ": " + locId;
                                _lastCanonicalKey = canonicalKey;
                                _lastDisplayName = displayName;
                                return true;
                            }
                        }
                    }
                    catch (Exception)
                    {
                    }

                    if (!string.IsNullOrEmpty(zone))
                    {
                        canonicalKey = "zone:" + zone.Trim().ToLowerInvariant();
                        displayName = "区域: " + zone;
                        _lastCanonicalKey = canonicalKey;
                        _lastDisplayName = displayName;
                        return true;
                    }

                    // 流式加载间隙沿用上一帧有效场景，防止切区掉线/闪烁
                    if (isLoading && !string.IsNullOrEmpty(_lastCanonicalKey))
                    {
                        canonicalKey = _lastCanonicalKey;
                        displayName = _lastDisplayName + " [加载中]";
                        return true;
                    }
                }
            }
            catch (Exception)
            {
            }

            // 兜底：从 Unity SceneManager 挑选最主要的非公共玩法场景
            return TryGetFallbackUnityScene(out canonicalKey, out displayName);
        }

        private static bool TryGetFallbackUnityScene(out string canonicalKey, out string displayName)
        {
            canonicalKey = "";
            displayName = "未进入场景";

            string best = null;
            int count = SceneManager.sceneCount;
            for (int i = 0; i < count; i++)
            {
                Scene s = SceneManager.GetSceneAt(i);
                if (!s.IsValid() || !s.isLoaded || string.IsNullOrEmpty(s.name)) continue;
                string lower = s.name.ToLowerInvariant();
                if (lower.Contains("boot") || lower.Contains("splash") || lower.Contains("common") ||
                    lower.Contains("global") || lower.Contains("ui") || lower.Contains("audio") ||
                    lower.Contains("menu"))
                {
                    continue;
                }
                best = s.name;
                break;
            }

            if (string.IsNullOrEmpty(best))
            {
                Scene active = SceneManager.GetActiveScene();
                if (active.IsValid() && active.isLoaded && !string.IsNullOrEmpty(active.name))
                {
                    best = active.name;
                }
            }

            if (string.IsNullOrEmpty(best))
            {
                return false;
            }

            canonicalKey = "unity:" + best.Trim().ToLowerInvariant();
            displayName = "场景: " + best;
            _lastCanonicalKey = canonicalKey;
            _lastDisplayName = displayName;
            return true;
        }

        public static bool TrySampleLocalPlayer(out SampleResult result)
        {
            result = default(SampleResult);

            if (IsInMainMenu())
            {
                return false;
            }

            try
            {
                PawnManager pm = PawnManager.Instance;
                if (pm == null)
                {
                    return false;
                }

                GameObject mc = pm.MCGameObject;
                if (mc == null || !mc.activeInHierarchy)
                {
                    return false;
                }

                PawnControllerSwitcher switcher = pm.PawnControllerSwitcher;
                ClimbingV2PawnController climber = null;
                WalkingPawnController walker = null;
                PawnControllerSwitcher.Mode mode = PawnControllerSwitcher.Mode.None;
                byte charId = 1; // 默认 Aava
                string charName = "Aava";

                if (switcher != null)
                {
                    mode = switcher.CurrentMode;
                    climber = switcher.climbingPawnController;
                    walker = switcher.walkingPawnController;
                    try
                    {
                        var ch = switcher.Character;
                        charId = (byte)ch;
                        string chStr = ch.ToString();
                        if (chStr == "Marco") charName = "Marco";
                        else if (chStr == "Aava") charName = "Aava";
                    }
                    catch (Exception)
                    {
                    }
                }
                if (climber == null) climber = pm.ClimbingPawnController;
                if (walker == null) walker = pm.WalkingPawnController;

                Animator anim = ResolveAnimator(mc, climber);

                // 状态位映射
                PlayerFlags flags = PlayerFlags.None;
                string modeLabel = "待机";
                switch (mode)
                {
                    case PawnControllerSwitcher.Mode.Walking:
                        flags |= PlayerFlags.Grounded;
                        modeLabel = "行走";
                        break;
                    case PawnControllerSwitcher.Mode.Climbing:
                        flags |= PlayerFlags.Climbing;
                        modeLabel = "攀爬";
                        break;
                    case PawnControllerSwitcher.Mode.Flying:
                        modeLabel = "飞行";
                        break;
                    case PawnControllerSwitcher.Mode.Hovering:
                        flags |= PlayerFlags.Falling;
                        modeLabel = "滞空";
                        break;
                }

                if (climber != null)
                {
                    try
                    {
                        if (climber.IsFalling || climber.IsSecureFalling)
                        {
                            flags |= PlayerFlags.Falling;
                            modeLabel = climber.IsSecureFalling ? "绳索保护坠落" : "坠落";
                        }
                        if (climber.AtLeastOneHandHoldARope || climber.RopeToVoidIsActivated)
                        {
                            flags |= PlayerFlags.Roped;
                        }
                        if (climber.atLeastOneLimbHasGrab)
                        {
                            flags |= PlayerFlags.Gripping;
                        }
                        if (climber.IsProfitingFromRestBonus)
                        {
                            flags |= PlayerFlags.Resting;
                            modeLabel = "休整";
                        }
                    }
                    catch (Exception)
                    {
                    }
                }

                Vector3 rootPos = mc.transform.position;
                Quaternion rootRot = mc.transform.rotation;

                // 提取 15 关节点，并以 Hips 为中心锚定，确保攀爬/悬垂/行走坐标绝对准确
                SkeletonPose skeleton = null;
                Transform[] bones = ResolveBones(mc, anim);
                if (bones != null && bones[0] != null)
                {
                    Transform hips = bones[0];
                    // 脚底近似锚点 = 骨盆下移 0.92m，兼容未启用骨骼时的胶囊占位
                    rootPos = hips.position - Vector3.up * 0.92f;
                    skeleton = new SkeletonPose();
                    skeleton.CharacterId = charId;
                    skeleton.Mode = (byte)mode;

                    for (int i = 0; i < SkeletonPose.JointCount; i++)
                    {
                        Transform bt = bones[i];
                        Vector3 wp = bt != null ? bt.position : hips.position;
                        Vector3 rel = wp - rootPos;
                        skeleton.Joints[i] = new Vec3(rel.x, rel.y, rel.z);
                    }
                }

                Vector3 vel = Vector3.zero;
                bool hasVel = false;
                if (switcher != null)
                {
                    try
                    {
                        vel = switcher.Velocity;
                        hasVel = true;
                    }
                    catch (Exception)
                    {
                    }
                }
                else if (walker != null)
                {
                    try
                    {
                        vel = walker.Velocity;
                        hasVel = true;
                    }
                    catch (Exception)
                    {
                    }
                }

                result.Valid = true;
                result.RootTransform = mc.transform;
                result.Position = rootPos;
                result.Rotation = rootRot;
                result.Velocity = vel;
                result.HasVelocity = hasVel;
                result.Flags = flags;
                result.Skeleton = skeleton;
                result.ModeLabel = modeLabel;
                result.Description = charName + " (" + modeLabel + (skeleton != null ? " · 15骨骼" : "") + ")";
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool TryGetLocalModelSource(out GameObject mcObject, out Transform[] bones15)
        {
            mcObject = null;
            bones15 = null;
            if (IsInMainMenu()) return false;
            try
            {
                PawnManager pm = PawnManager.Instance;
                if (pm == null) return false;
                GameObject mc = pm.MCGameObject;
                if (mc == null || !mc.activeInHierarchy) return false;

                PawnControllerSwitcher switcher = pm.PawnControllerSwitcher;
                ClimbingV2PawnController climber = switcher != null ? switcher.climbingPawnController : pm.ClimbingPawnController;
                Animator anim = ResolveAnimator(mc, climber);
                Transform[] bones = ResolveBones(mc, anim);
                if (bones == null || bones[0] == null) return false;

                mcObject = mc;
                bones15 = bones;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool TryTeleportTo(Vector3 targetPos, Quaternion targetRot, out string message)
        {
            message = string.Empty;
            try
            {
                PawnManager pm = PawnManager.Instance;
                if (pm == null || pm.MCGameObject == null)
                {
                    message = "尚未进入游戏场景，无法传送";
                    return false;
                }

                Vector3 safePos = targetPos + Vector3.up * 0.35f;
                PawnControllerSwitcher switcher = pm.PawnControllerSwitcher;
                if (switcher != null)
                {
                    switcher.TransitionToMode(
                        PawnControllerSwitcher.Mode.Walking,
                        new Il2CppSystem.Nullable<Vector3>(safePos),
                        new Il2CppSystem.Nullable<Quaternion>(targetRot),
                        true,
                        PawnControllerSwitcher.Context.None,
                        true);
                    message = "已传送到队友附近";
                    return true;
                }

                pm.MCGameObject.transform.position = safePos;
                pm.MCGameObject.transform.rotation = targetRot;
                message = "已移动至队友位置";
                return true;
            }
            catch (Exception e)
            {
                message = "传送失败：" + e.Message;
                return false;
            }
        }

        private static Animator ResolveAnimator(GameObject mc, ClimbingV2PawnController climber)
        {
            if (climber != null)
            {
                try
                {
                    Animator a = climber.Animator;
                    if (a != null) return a;
                }
                catch (Exception)
                {
                }
            }

            if (_cachedMcObject == mc && _cachedAnimator != null)
            {
                return _cachedAnimator;
            }

            _cachedMcObject = mc;
            _cachedBones = null;
            _cachedAnimator = mc.GetComponentInChildren<Animator>();
            return _cachedAnimator;
        }

        private static Transform[] ResolveBones(GameObject mc, Animator anim)
        {
            if (_cachedMcObject == mc && _cachedBones != null && _cachedBones[0] != null)
            {
                return _cachedBones;
            }

            // 1) 优先使用 Humanoid Animator
            if (anim != null && anim.isHuman)
            {
                Transform hips = SafeGetBone(anim, HumanBodyBones.Hips);
                if (hips != null)
                {
                    Transform[] arr = new Transform[SkeletonPose.JointCount];
                    Transform spine = SafeGetBone(anim, HumanBodyBones.Spine);
                    for (int i = 0; i < TrackedBones.Length; i++)
                    {
                        arr[i] = SafeGetBone(anim, TrackedBones[i]);
                        if (arr[i] == null && i == 1) arr[i] = spine;
                    }
                    _cachedMcObject = mc;
                    _cachedBones = arr;
                    return arr;
                }
            }

            // 2) 回退：按骨骼命名规则在角色层级中匹配（适配 Generic 骨架）
            var all = mc.GetComponentsInChildren<Transform>();
            if (all == null || all.Count == 0) return null;

            Transform[] found = new Transform[SkeletonPose.JointCount];
            for (int i = 0; i < all.Count; i++)
            {
                Transform t = all[i];
                if (t == null) continue;
                string n = t.name.ToLowerInvariant();
                if (n.Contains("ik") || n.Contains("target") || n.Contains("pole") || n.Contains("hint") || n.Contains("ref")) continue;

                if (found[0] == null && (n == "hips" || n == "pelvis" || n.EndsWith("_hips") || n.EndsWith("_pelvis") || n.Contains("hip_c"))) found[0] = t;
                else if (found[1] == null && (n.Contains("chest") || n.Contains("spine2") || n.Contains("spine_02") || n.Contains("spine_2"))) found[1] = t;
                else if (found[2] == null && (n == "head" || n.EndsWith("_head") || n.EndsWith(":head") || n.Contains("head_c"))) found[2] = t;
                else if (found[3] == null && IsLeft(n) && (n.Contains("upperarm") || n.Contains("shoulder_l") || n.Contains("arm_l") || n.Contains("uparm"))) found[3] = t;
                else if (found[4] == null && IsLeft(n) && (n.Contains("forearm") || n.Contains("lowerarm") || n.Contains("elbow"))) found[4] = t;
                else if (found[5] == null && IsLeft(n) && (n.Contains("hand") || n.Contains("wrist")) && !n.Contains("thumb") && !n.Contains("index") && !n.Contains("finger")) found[5] = t;
                else if (found[6] == null && IsRight(n) && (n.Contains("upperarm") || n.Contains("shoulder_r") || n.Contains("arm_r") || n.Contains("uparm"))) found[6] = t;
                else if (found[7] == null && IsRight(n) && (n.Contains("forearm") || n.Contains("lowerarm") || n.Contains("elbow"))) found[7] = t;
                else if (found[8] == null && IsRight(n) && (n.Contains("hand") || n.Contains("wrist")) && !n.Contains("thumb") && !n.Contains("index") && !n.Contains("finger")) found[8] = t;
                else if (found[9] == null && IsLeft(n) && (n.Contains("thigh") || n.Contains("upleg") || n.Contains("upperleg"))) found[9] = t;
                else if (found[10] == null && IsLeft(n) && (n.Contains("calf") || n.Contains("shin") || n.Contains("lowerleg") || n.Contains("knee"))) found[10] = t;
                else if (found[11] == null && IsLeft(n) && (n.Contains("foot") || n.Contains("ankle")) && !n.Contains("toe")) found[11] = t;
                else if (found[12] == null && IsRight(n) && (n.Contains("thigh") || n.Contains("upleg") || n.Contains("upperleg"))) found[12] = t;
                else if (found[13] == null && IsRight(n) && (n.Contains("calf") || n.Contains("shin") || n.Contains("lowerleg") || n.Contains("knee"))) found[13] = t;
                else if (found[14] == null && IsRight(n) && (n.Contains("foot") || n.Contains("ankle")) && !n.Contains("toe")) found[14] = t;
            }

            if (found[0] != null)
            {
                _cachedMcObject = mc;
                _cachedBones = found;
                return found;
            }
            return null;
        }

        private static bool IsLeft(string n)
        {
            return n.Contains("left") || n.EndsWith("_l") || n.EndsWith(".l") || n.Contains("_l_") || n.StartsWith("l_");
        }

        private static bool IsRight(string n)
        {
            return n.Contains("right") || n.EndsWith("_r") || n.EndsWith(".r") || n.Contains("_r_") || n.StartsWith("r_");
        }

        private static Transform SafeGetBone(Animator anim, HumanBodyBones bone)
        {
            try
            {
                return anim.GetBoneTransform(bone);
            }
            catch (Exception)
            {
                return null;
            }
        }
#else
        public static bool IsInMainMenu() { return false; }

        public static bool TryGetSceneIdentity(out string canonicalKey, out string displayName, out bool isLoading)
        {
            canonicalKey = "";
            displayName = "";
            isLoading = false;
            return false;
        }

        public static bool TrySampleLocalPlayer(out SampleResult result)
        {
            result = default(SampleResult);
            return false;
        }

        public static bool TryGetLocalModelSource(out GameObject mcObject, out Transform[] bones15)
        {
            mcObject = null;
            bones15 = null;
            return false;
        }

        public static bool TryTeleportTo(Vector3 targetPos, Quaternion targetRot, out string message)
        {
            message = "当前构建未启用 Cairn 原生桥接";
            return false;
        }
#endif
    }
}
