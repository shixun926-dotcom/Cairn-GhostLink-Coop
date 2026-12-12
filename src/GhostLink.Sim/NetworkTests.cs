using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using GhostLink;

namespace GhostLink.Sim
{
    internal static class NetworkTests
    {
        public static int Run()
        {
            using (var session = new NetworkSession(new NetConfig { port = 49210, enableDiscovery = false }, NullLog.Instance))
            using (var sender = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            using (var stranger = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                try
                {
                    var endpoint = new IPEndPoint(IPAddress.Loopback, 49210);
                    Action<int> pump = ms => { double end = Clock.NowMs + ms; while (Clock.NowMs < end) { session.Poll(); Thread.Sleep(5); } };
                    Action<byte[]> send = data => { sender.Send(data, data.Length, endpoint); pump(60); };
                    Func<ushort, float, byte[]> state = (seq, x) => Protocol.BuildState(42, seq, seq, new Vec3(x, 0, 0), Quat.Identity, Vec3.Zero, PlayerFlags.None, Tlv.BuildSceneTag(new SceneTag(1, 1)));
                    session.Start();
                    send(state(1, 1));
                    Check(session.Peers.Count == 0, "未握手状态包不能建立玩家");
                    send(Protocol.BuildIdentity(MessageType.Hello, 42, 1, "test", 49211, Protocol.FeaturesAll));
                    send(state(65535, 10)); send(state(0, 20));
                    Check(session.Peers[0].StatePackets == 2, "状态序号正确跨越65535回绕");
                    send(state(65534, 99)); send(state(0, 88));
                    Check(session.Peers[0].StatePackets == 2, "丢弃乱序及重复状态");
                    send(state(1, float.NaN)); send(state(2, float.PositiveInfinity));
                    Check(session.Peers[0].StatePackets == 2, "拒绝NaN和无限坐标");
                    byte[] spoofed = state(3, 333); stranger.Send(spoofed, spoofed.Length, endpoint); pump(100);
                    Check(session.Peers[0].StatePackets == 2, "不同来源地址不能覆盖已握手玩家");
                    send(state(3, 30)); pump(150);
                    Check(Math.Abs(session.Peers[0].SamplePose(session.NowMs, session.Config).Pos.X - 30) < .001, "有效坐标仍正常更新");
                    int generation = session.Generation;
                    for (int i = 0; i < 5; i++) { session.Stop(); session.Start(); }
                    Check(session.Generation > generation && session.Peers.Count == 0, "连续停止重启清理线程与对端");
                    send(Protocol.BuildIdentity(MessageType.Hello, 43, 1, "restart", 49211, Protocol.FeaturesAll));
                    Check(session.Peers.Count == 1, "重启后可以重新握手");

                    // 15 骨骼 + 场景标签组合 TLV 往返测试
                    var skel = new SkeletonPose { CharacterId = 1, Mode = 2 };
                    for (int i = 0; i < SkeletonPose.JointCount; i++)
                        skel.Joints[i] = new Vec3(i * 0.125f, 0.5f + i * 0.08f, -0.3f + i * 0.05f);
                    byte[] combinedExt = Tlv.Concat(Tlv.BuildSceneTag(new SceneTag(0x1234, 7)), Tlv.BuildSkeleton(skel));
                    Check(combinedExt.Length <= Protocol.MaxExtBytes, "场景+15骨骼 TLV 长度在 128 字节以内 (" + combinedExt.Length + "B)");
                    send(Protocol.BuildState(43, 10, 10, new Vec3(5, 10, 15), Quat.Identity, Vec3.Zero, PlayerFlags.Climbing | PlayerFlags.Gripping, combinedExt));
                    pump(150);
                    var sampled = session.Peers[0].SamplePose(session.NowMs, session.Config);
                    SkeletonPose decoded;
                    Check(sampled.HasScene && sampled.Scene.SceneId == 0x1234 && Tlv.TryReadSkeleton(sampled.Ext, out decoded) &&
                          decoded.CharacterId == 1 && decoded.Mode == 2 &&
                          Math.Abs(decoded.Joints[5].X - skel.Joints[5].X) < 0.002f &&
                          Math.Abs(decoded.Joints[14].Y - skel.Joints[14].Y) < 0.002f,
                          "15 骨骼姿态与场景标签组合传输精确还原");

                    Console.WriteLine("网络回归全部通过"); return 0;
                }
                catch (Exception e) { Console.WriteLine("FAIL: " + e); return 1; }
            }
        }
        private static void Check(bool value, string message)
        { if (!value) throw new Exception(message); Console.WriteLine("PASS: " + message); }
    }
}
