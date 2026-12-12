using System;
using System.IO;
using BepInEx;
using GhostLink.Client;

#if GHOSTLINK_IL2CPP
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.Injection;

namespace GhostLink.Cairn
{
    /// <summary>
    /// BepInEx 6（IL2CPP）入口。目标游戏为 Unity 6000.0.72f1 + IL2CPP，必须走这条路径。
    ///
    /// 关键差异：IL2CPP 下自定义 MonoBehaviour 必须先 ClassInjector.RegisterTypeInIl2Cpp，
    /// 否则 AddComponent 会抛 "type is not registered in the IL2CPP domain"。
    /// </summary>
    [BepInPlugin(PluginGuid, "GhostLink (LAN Ghost Sync)", PluginVersion)]
    public sealed class GhostLinkPlugin : BasePlugin
    {
        public const string PluginGuid = "ghostlink.cairn";
        public const string PluginVersion = "0.5.0";

        public override void Load()
        {
            try
            {
                // 所有自定义 MonoBehaviour 都要注册，缺一个就会在 AddComponent 时抛异常
                ClassInjector.RegisterTypeInIl2Cpp<GhostLinkRuntime>();
                ClassInjector.RegisterTypeInIl2Cpp<GhostViewManager>();
            }
            catch (Exception e)
            {
                Log.LogError("注册幽灵渲染类型失败，插件停用：" + e.Message);
                return;
            }

            string dir = Path.Combine(Paths.ConfigPath, "GhostLink");
            try
            {
                Directory.CreateDirectory(dir);
            }
            catch (Exception)
            {
                // 目录已存在或无权限时退化到插件目录
            }

            GhostLinkRuntime.Install(Path.Combine(dir, "ghostlink.json"), LogInfo, LogWarn);
        }

        private void LogInfo(string message)
        {
            Log.LogInfo(message);
        }

        private void LogWarn(string message)
        {
            Log.LogWarning(message);
        }
    }
}
#else
namespace GhostLink.Cairn
{
    /// <summary>
    /// BepInEx 5（Mono）入口。仅负责定位配置文件并启动运行时，不含任何游戏逻辑。
    /// 编译目标为 IL2CPP 时走上面的分支，本实现不会被包含。
    /// </summary>
    [BepInPlugin(PluginGuid, "GhostLink (LAN Ghost Sync)", PluginVersion)]
    public sealed class GhostLinkPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "ghostlink.cairn";
        public const string PluginVersion = "0.5.0";

        private void Awake()
        {
            string dir = Path.Combine(Paths.ConfigPath, "GhostLink");
            try
            {
                Directory.CreateDirectory(dir);
            }
            catch (Exception)
            {
                // 目录已存在或无权限时退化到插件目录
            }

            string path = Path.Combine(dir, "ghostlink.json");
            GhostLinkRuntime.Install(path, LogInfo, LogWarn);
        }

        private void LogInfo(string message)
        {
            Logger.LogInfo(message);
        }

        private void LogWarn(string message)
        {
            Logger.LogWarning(message);
        }
    }
}
#endif
